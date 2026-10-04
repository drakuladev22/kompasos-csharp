using System;
using System.IO;
using System.Linq;
using System.Windows;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.FaceControl;
using KompasOS.Infrastructure.Security;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using KompasOS.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Extensions.Logging;

namespace KompasOS.UI;

/// <summary>
/// SPEC Faza 4 — <c>IHost</c>/DI container və Serilog burada qurulur.
/// FAZA 5-də <see cref="ISupabaseService"/> HealthCheck açılışda çağırılır.
/// </summary>
public partial class App : Application
{
    private IHost? _host;

    /// <summary>
    /// Serilog qurulana qədər <see cref="NullLogger{T}"/>-dir, sonra `OnStartup` real
    /// logger-i qoyur. NİYƏ nullable DEYİL: sahə `ILogger&lt;App&gt;?` olanda lambda və
    /// `await`-dən sonrakı çağırışlarda null-analiz sıfırlanır və CS8604 verirdi — CI
    /// `/warnaserror` qapısını məhz bu 5 sətir bağlayırdı. Null-obyekt naxışı ilə həm
    /// xəbərdarlıq yox olur, həm də startup-dan ƏVVƏLKİ log çağırışı NRE atmır (əvvəllər
    /// atırdı). Eyni naxış <c>NpgsqlDataSourceProvider</c>-də də var.
    /// </summary>
    private ILogger<App> _logger = NullLogger<App>.Instance;
    private string? _captureMode;

    /// <summary>
    /// `--scenario <qovluq>` — REAL İŞ GÜNÜ ssenarisi (bax <see cref="Diagnostics.WorkdayScenario"/>).
    ///
    /// <para>
    /// Ayrı QA şirkətində işləyir: tenant/mağaza/CEO ID-ləri env-dən gəlir
    /// (<c>KOMPASOS_SCENARIO_TENANT</c>, <c>_STORE</c>, <c>_CEO</c>, <c>_ROOT</c>) ki,
    /// alət heç vaxt müştərinin real şirkətinə YAZMASIN. ID verilməsə rejim işə düşmür.
    /// </para>
    /// </summary>
    private string? _scenarioMode;

    /// <summary>
    /// `--seed-qa <filial> <isci>` — QA şirkətini hədəf ölçüsünə GENİŞLƏNDİRİR.
    ///
    /// <para>
    /// Yalnız ÇATIŞMAYANI yaradır (idempotent) və məhsulun öz use-case-lərini çağırır —
    /// xam <c>INSERT</c> trigger/RBAC qapılarını yan keçərdi. Şirkət və CEO ID-ləri
    /// <c>KOMPASOS_SCENARIO_TENANT</c> / <c>_CEO</c>-dan gəlir: verilməsə rejim İŞƏ
    /// DÜŞMÜR, ona görə alət təsadüfən müştərinin real şirkətinə yaza bilməz.
    /// </para>
    /// </summary>
    private (int Stores, int Employees)? _seedQa;

    /// <summary>`--press-twice` — düymə auditində hər əmr ardıcıl iki dəfə basılır.</summary>
    private bool _pressTwice;

    /// <summary>
    /// `--capture-role <rol>` — çəkilişin HANSI ROLLA aparılacağı.
    ///
    /// <para>
    /// <b>Niyə lazım oldu:</b> çəkiliş həmişə <c>Root</c> ilə işləyirdi, yəni skrinşot
    /// dəsti «Root nə görür» sualına cavab verirdi. Sahibin sualı isə «HƏR ROL nə görür,
    /// düymələri işləyirmi» idi — ona yalnız hər rolla ayrıca gəzinti cavab verir.
    /// Verilməsə əvvəlki davranış qalır (Root).
    /// </para>
    /// </summary>
    private KompasOS.Core.Domain.Auth.SystemRole _captureRole =
        KompasOS.Core.Domain.Auth.SystemRole.Root;

    /// <summary>
    /// `--press-buttons` — çəkiliş zamanı hər ekranın hər düyməsi BASILIR və bazadakı
    /// izi ölçülür (bax <see cref="Diagnostics.ButtonPressAudit"/>). Yazan əmrlər icra
    /// olunduğu üçün YALNIZ atılacaq QA şirkətində işlədilməlidir.
    /// </summary>
    private Diagnostics.ButtonPressAudit? _buttonAudit;

    /// <summary>Audit rejimində açılan modal pəncərələri bağlayan fon nəzarətçisi.</summary>
    private Diagnostics.ModalWatchdog? _modalWatchdog;

    /// <summary>
    /// ÖLÜ DÜYMƏ AUDİTİNİN toplayıcısı — çəkilən hər ekrandan tapıntılar bura yığılır.
    /// Yalnız çəkiliş rejimində doldurulur; bax <see cref="InteractionAudit"/>.
    /// </summary>
    private readonly List<KompasOS.UI.Services.InteractionAudit.Finding> _deadControls = new();

    /// <summary>
    /// <c>--capture-tenant &lt;guid&gt;</c> ilə verilən şirkət. <c>null</c> → Root (cross-tenant) sessiya.
    ///
    /// <para>
    /// <b>Niyə lazım oldu:</b> capture rejimi əvvəl HƏMİŞƏ <c>TenantScope.Root</c> ilə işləyirdi.
    /// Root sessiyada şirkət seçilməyibsə tenant-a bağlı ekranlar (Telegram, webhook, plugin,
    /// brendinq, kampaniya, kataloq, sənəd, overtime…) data yükləyə BİLMİR — nəticədə alət
    /// 41 ekrandan 20-si üçün boş/xətalı şəkil çıxarırdı. Yəni nə sənəd/marketinq üçün
    /// yararlı skrinşot alınırdı, nə də «hansı ekran həqiqətən sınıqdır» sualına cavab.
    /// </para>
    /// <para>
    /// İndi real şirkət ID-si veriləndə alət MÜŞTƏRİNİN gördüyü vəziyyəti render edir və
    /// beləliklə diaqnostika dəyəri qazanır. Root rejimi qəsdən saxlanılıb — vendor
    /// cross-tenant ekranlarını da yoxlamaq lazım ola bilər.
    /// </para>
    /// </summary>
    private Guid? _captureTenantId;

    /// <summary>
    /// <c>--capture-actor &lt;guid&gt;</c> ilə verilən REAL işçi ID-si. <c>null</c> → sintetik ID.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> capture rejimi aktor kimi <c>Guid.NewGuid()</c> işlədirdi — yəni
    /// <c>kompasos.employees</c>-də OLMAYAN bir ID. Nəticədə hər audit yazısı
    /// <c>audit_logs.actor_id</c> xarici açarını pozurdu (<c>23503</c>), audit istisnası isə
    /// qayda üzrə UDULMUR — ona görə onlarla ekran «yüklənmədi» kimi görünürdü. Bunlar
    /// MƏHSUL qüsuru deyildi, alətin öz artefaktı idi və diaqnostikanı yanıltmışdı.
    /// </para>
    /// <para>
    /// Real ID veriləndə audit yazısı keçir və çıxan şəkillər həqiqətən istifadəçinin
    /// gördüyü ekranlardır — həm sənəd/marketinq skrinşotu, həm də düzgün diaqnostika üçün.
    /// </para>
    /// </summary>
    private Guid? _captureActorId;

    /// <summary>Sistem səviyyəli hərəkətsizlik sayğacı — bax <c>SystemIdleProbe</c>.</summary>
    private KompasOS.UI.Services.SystemIdleProbe? _systemIdleProbe;

    /// <summary>
    /// `--capture-size <en>x<hündürlük>` — skrinşot alınmazdan əvvəl pəncərənin ölçüsü.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> alət yalnız maksimal pəncərədə render edirdi və DAR pəncərədə
    /// sınan tərtibatlar (sütunların üst-üstə düşməsi, mətnin kəsilməsi) heç vaxt görünmürdü.
    /// Məhz belə bir qüsur istifadəçi tərəfindən tapıldı: profil paneli tam ekranda
    /// düzgün, kiçildilmiş pəncərədə isə dağınıq idi.
    /// </para>
    /// </summary>
    private (int Width, int Height)? _captureSize;

    /// <summary>Y-16 — UI donmasını AYRI axından ölçən nəzarətçi (bax <c>WireSessionTimeout</c> yaxınlığı).</summary>
    private KompasOS.UI.Services.MainThreadWatchdog? _uiWatchdog;

    /// <summary>
    /// Çəkiliş rejimində bağlantı xətalarını toplayan qeydedici.
    ///
    /// <para>
    /// Ölü düymə heç bir yerdə xəta vermir — WPF onu yalnız izləmə mənbəyinə yazır.
    /// Bütün marşrutlar ardıcıl açıldığı üçün bir qaçış BÜTÜN ekranların qüsurlarını verir
    /// (bax <see cref="KompasOS.UI.Services.BindingErrorRecorder"/>).
    /// </para>
    /// </summary>
    private KompasOS.UI.Services.BindingErrorRecorder? _bindingErrors;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host hələ qurulmayıb.");

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF hardware render bəzi mühitlərdə (RDP, DirectX drayver konflikti, "ağ ekran" səhvi)
        // problem yaradır — səhv görüntü DWM composition tərəfindən boş çərçivəyə çevrilir.
        // Software render-ə keçmək bu problemi həll edir (performansı çətin görünəcək qədər azaltmır).
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var configDir = Path.Combine(programData, "KompasOS");
        Directory.CreateDirectory(configDir);
        var logDir = Path.Combine(configDir, "logs");
        Directory.CreateDirectory(logDir);
        var configPath = Path.Combine(configDir, "kompasos.config");

        // Fatal safety net — Serilog qurulmamışdan ƏVVƏL qoşulur, çünki XAML/DI init crash-ları
        // Serilog-a çatmır. XamlParseException varsa fayl/sətir də yazır (əsl root cause fayl).
        // ─────────── FATAL İSTİSNA HƏM DƏ ƏSAS JURNALA YAZILIR ───────────
        //
        // NƏ SINMIŞDI (ölçülüb, 2026-09-21). Tutulmamış istisna YALNIZ bu ayrı fayla
        // düşürdü və üstəlik UTC möhürü ilə, əsas jurnal isə yerli vaxtla yazır. Nəticədə
        // `kompasos-<gün>.log`-un SON sətri nəzarətçinin «UI_THREAD_FROZEN» sətri olurdu
        // (proses ölərkən pong gəlmir) — yəni jurnal çökməni DONMA kimi göstərirdi və
        // əsl səbəb başqa faylda, başqa saat qurşağında qalırdı. Dörd çökmə məhz belə
        // səhv oxundu.
        //
        // İndi əsas jurnal özü-özünə yetərlidir: son sətir əsl səbəbi adlandırır.
        // Fayl isə QALIR — Serilog qurulmamışdan ƏVVƏLki (XAML/DI) çökmələr üçün yeganə
        // torbadır və o hallarda əsas jurnal hələ mövcud deyil.
        var crashLog = Path.Combine(logDir, "startup-crash.log");
        void WriteCrash(string prefix, Exception ex, bool fatal)
        {
            // 1) ƏSAS JURNAL — Serilog qurulubsa. Statik `Log` qurulmayıb isə səssiz
            //    no-op-dur, yəni bu çağırış erkən çökmələrdə də təhlükəsizdir.
            try
            {
                if (fatal)
                {
                    Log.Fatal(ex, "FATAL_UNHANDLED source={Source} — proses dayanır: {Message}",
                        prefix, ex.Message);
                    // Proses bir neçə saniyəyə ölür; sətrin diskə ÇATMASI üçün flush
                    // məcburidir. Yalnız fatal yolda: `UnobservedTaskException` prosesi
                    // öldürmür və orada flush qalan sessiyanın loglarını kəsərdi.
                    Log.CloseAndFlush();
                }
                else
                {
                    Log.Error(ex, "UNOBSERVED_TASK_EXCEPTION source={Source}: {Message}",
                        prefix, ex.Message);
                }
            }
            catch (Exception logEx)
            {
                System.Diagnostics.Trace.WriteLine($"[KompasOS.CrashWriter/serilog] {logEx}");
            }

            // 2) AYRI FAYL — Serilog-dan ƏVVƏLki çökmələr üçün. Möhür artıq əsas jurnalla
            //    EYNİ formatdadır (yerli vaxt + ofset) ki, iki fayl əl ilə tutuşdurula bilsin.
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {prefix} → {ex.GetType().FullName}: {ex.Message}");
                for (var cur = ex; cur is not null; cur = cur.InnerException)
                {
                    if (cur is System.Windows.Markup.XamlParseException xpe)
                        sb.AppendLine($"  XAML: {xpe.BaseUri} line {xpe.LineNumber} col {xpe.LinePosition}");
                    if (cur is System.Windows.Markup.XamlParseException || !ReferenceEquals(cur, ex))
                        sb.AppendLine($"  → {cur.GetType().FullName}: {cur.Message}");
                }
                sb.AppendLine(ex.ToString());
                sb.AppendLine(new string('-', 60));
                File.AppendAllText(crashLog, sb.ToString());
            }
            catch (Exception logEx)
            {
                // Senior review #35 fix: səssiz catch əvəzinə Trace/EventLog-a düş
                // ki, developer DebugView / Event Viewer ilə ən azı fərqli mənbədə görə bilsin.
                System.Diagnostics.Trace.WriteLine($"[KompasOS.CrashWriter] {logEx}");
            }
        }
        // Nəzarətçi fatal yolda BİRİNCİ susdurulur — yazı əməliyyatlarından da əvvəl.
        // Ardıcıllıq vacibdir: `Log.CloseAndFlush()` bir neçə yüz millisaniyə çəkə bilər
        // və həmin müddətdə nəzarətçinin taymeri hələ işləsəydi, susdurmaq istədiyimiz
        // yalançı «donma» sətri məhz ora düşərdi.
        void StandDownWatchdog(string source)
        {
            try { _uiWatchdog?.NoteFatalFault(source); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[KompasOS.StandDown] {ex}"); }
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            StandDownWatchdog("AppDomain.UnhandledException");
            if (args.ExceptionObject is Exception ex)
                WriteCrash("AppDomain.UnhandledException", ex, fatal: true);
        };
        DispatcherUnhandledException += (_, args) =>
        {
            StandDownWatchdog("Dispatcher.UnhandledException");
            WriteCrash("Dispatcher.UnhandledException", args.Exception, fatal: true);
            args.Handled = false;
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // Bu, prosesi ÖLDÜRMÜR — nəzarətçi susdurulmur və flush edilmir.
            WriteCrash("Task.UnobservedException", args.Exception, fatal: false);
        };

        // Diaqnostik: hər açılışda argument-ləri qeyd et.
        try
        {
            var argsLog = Path.Combine(configDir, "startup.log");
            File.AppendAllText(argsLog, $"[{DateTime.UtcNow:o}] args=[{string.Join(", ", e.Args)}]\n");
        }
        catch (Exception logEx)
        {
            System.Diagnostics.Trace.WriteLine($"[KompasOS.StartupLog] {logEx}");
        }

        // Bootstrap: `--onboard-config` bayrağı ilə açılanda konfiqurasiyanı env-dən yazır və çıxır.
        // Kredentiallar heç vaxt CLI arqumenti kimi ötürülmür — env-dən oxunur ki, proses siyahısına düşməsin.
        if (Array.IndexOf(e.Args, "--onboard-config") >= 0)
        {
            RunOnboardMode(configPath);
            Shutdown(0);
            return;
        }

        // Diaq: `--dump-schema` DB-dən cədvəl/permission_flags/system_limits siyahılarını JSON-a yazır.
        // Sirlər faylda yoxdur — yalnız metadata (adlar).
        if (Array.IndexOf(e.Args, "--dump-schema") >= 0)
        {
            RunDumpSchemaMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // Operator: `--apply-migrations` — `migrations\` qovluğundakı SQL fayllarını SIRA ilə
        // tətbiq edir və `kompasos.schema_migrations` reyestrində qeyd edir.
        //
        // NİYƏ: bu addım satış yolunun ƏN BÖYÜK maneəsi idi — müştəri beş faylı əl ilə,
        // düzgün sıra ilə Supabase SQL Editor-dan icra etməli idi. Bir addım buraxılsa
        // proqram açılır, lakin heç kim daxil ola bilmir və səbəb görünmür.
        //
        // Qovluq `--migrations-dir <yol>` ilə verilə bilər; verilməsə `.exe`-nin yanındakı
        // `migrations\` işlədilir (quraşdırıcı onu məhz ora qoyur).
        if (Array.IndexOf(e.Args, "--apply-migrations") >= 0)
        {
            RunApplyMigrationsMode(configPath, e.Args).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // `--restore-backup <fayl>` — ehtiyat nüsxəni BOŞ bazaya bərpa edir (Bərpa ekranındakı
        // «Nüsxədən bərpa» ilə eyni mühərrik). Sirlər arqumentdə YOX, mühit dəyişənindədir —
        // arqumentlər prosess siyahısında hamıya görünür:
        //   KOMPASOS_RESTORE_PASSWORD    — bərpa şifrəsi (məcburi)
        //   KOMPASOS_RESTORE_TARGET_DSN  — boş hədəf bazanın DSN-i (məcburi)
        //   KOMPASOS_RESTORE_SWITCH=1    — uğurdan sonra bu kompüterin config-ini hədəfə keçir
        // Nəticə `%PROGRAMDATA%\KompasOS\restore-backup.log`-dadır.
        if (Array.IndexOf(e.Args, "--restore-backup") >= 0)
        {
            RunRestoreBackupMode(configPath, e.Args).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // Diaq: `--dump-employees` employees cədvəlindəki cari sətirləri log-a yazır.
        // Sirlər buraya düşmür — pin_hash `<redacted>` kimi göstərilir, yalnız metadata.
        if (Array.IndexOf(e.Args, "--dump-employees") >= 0)
        {
            RunDumpEmployeesMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // Bootstrap: `--seed-root` env-dən PIN oxu, Argon2id hash-lə, kompasos.employees-ə
        // Root roluyla INSERT et. İlk quraşdırma üçün single-shot.
        // Env dəyişənləri (heç vaxt CLI-də ötürülmür):
        //   KOMPASOS_SEED_ROOT_PIN         — 4-rəqəmli PIN (məcburi)
        //   KOMPASOS_SEED_ROOT_FULLNAME    — göstərilən ad (məcburi)
        //   KOMPASOS_SEED_ROOT_TENANT_ID   — mövcud tenant_id (məcburi əgər sxemada var)
        if (Array.IndexOf(e.Args, "--seed-root") >= 0)
        {
            RunSeedRootMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // Bootstrap: `--seed-password` env-dən username + password oxu, Argon2id hash-lə,
        // mövcud işçinin `password_hash` sütununu UPDATE et. Login test etmək üçün.
        //   KOMPASOS_SEED_PASSWORD_USERNAME — mövcud işçinin username-i (məcburi)
        //   KOMPASOS_SEED_PASSWORD          — yeni parol (məcburi)
        //   KOMPASOS_SEED_PASSWORD_TENANT_ID — tenant filter (opsional)
        if (Array.IndexOf(e.Args, "--seed-password") >= 0)
        {
            RunSeedPasswordMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // Bootstrap: `--provision-tenant` — vendor multi-tenant workflow.
        // Bir atomic tranzaksiyada YARADIR: lisenziya lövbəri (`kompasos.license_tenants`) +
        // vendor reyestri (`vendor.tenants`) + store + CEO + (opsional) Root.
        // Wizard-ı bypass edir — vendor operator PC-də bir neçə müştəri şirkəti idarə etmək üçün.
        // Env dəyişənləri (heç vaxt CLI-də ötürülmür):
        //   KOMPASOS_PROVISION_COMPANY_NAME        — tenant/şirkət adı (məcburi)
        //   KOMPASOS_PROVISION_STORE_CODE          — mağaza kodu (məcburi)
        //   KOMPASOS_PROVISION_STORE_NAME          — mağaza adı (məcburi)
        //   KOMPASOS_PROVISION_STORE_BRAND         — brand ID (məcburi)
        //   KOMPASOS_PROVISION_STORE_ADDRESS       — ünvan (opsional)
        //   KOMPASOS_PROVISION_CEO_FULLNAME        — CEO «Ad Soyad» (məcburi; ilk boşluqdan bölünür)
        //   KOMPASOS_PROVISION_CEO_USERNAME        — CEO login username (məcburi; ^[a-z0-9][a-z0-9._-]{2,31}$)
        //   KOMPASOS_PROVISION_CEO_PASSWORD        — CEO password (məcburi, ≥8 simvol)
        //   KOMPASOS_PROVISION_CEO_EMAIL           — CEO notification_email (opsional)
        //   KOMPASOS_PROVISION_CONTACT_EMAIL       — şirkət əlaqə e-poçtu (MƏCBURİ; verilməsə CEO_EMAIL
        //                                            işlədilir — `license_tenants.company_contact_email`
        //                                            NOT NULL + e-poçt CHECK)
        //   KOMPASOS_PROVISION_LICENSE_KEY         — mövcud lisenziya açarı (opsional; yoxdursa yaradılır)
        //   KOMPASOS_PROVISION_ROOT_PIN            — 4-rəqəm; verilirsə Root də yaradılır (opsional)
        //   KOMPASOS_PROVISION_ROOT_FULLNAME       — Root «Ad Soyad» (Root varsa məcburi)
        //   KOMPASOS_PROVISION_ROOT_PASSWORD       — Root Login paroluidir (opsional, ≥8 simvol).
        //                                            VERİLMƏSƏ Root Login ekranından daxil ola
        //                                            BİLMİR — Login yalnız username+parol qəbul
        //                                            edir, PIN isə fasilə modalı/Kiosk üçündür.
        // `provision-tenant.result` faylına yazır:
        //   TENANT_ID / STORE_ID / CEO_ID / ROOT_ID / LICENSE_KEY / STATUS=OK|FAILED
        if (Array.IndexOf(e.Args, "--provision-tenant") >= 0)
        {
            RunProvisionTenantMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // `--scenario <dir>` — real iş günü ssenarisi. Çəkilişlə EYNİ qabığı işlədir
        // (tam DI konteyneri qurulur), lakin ekran çəkmir: use-case-ləri real bazada,
        // real rollarla icra edir.
        var scenarioIdx = Array.IndexOf(e.Args, "--scenario");
        if (scenarioIdx >= 0)
        {
            _scenarioMode = scenarioIdx + 1 < e.Args.Length ? e.Args[scenarioIdx + 1] : "scenario-out";
            System.IO.Directory.CreateDirectory(_scenarioMode);
        }

        var seedIdx = Array.IndexOf(e.Args, "--seed-qa");
        if (seedIdx >= 0
            && seedIdx + 2 < e.Args.Length
            && int.TryParse(e.Args[seedIdx + 1], out var wantStores)
            && int.TryParse(e.Args[seedIdx + 2], out var wantEmployees))
        {
            _seedQa = (wantStores, wantEmployees);
        }

        // `--capture-screens <dir>` — hər view-u ardıcıl renderləyib PNG-yə saxlayır.
        // Sənədləşmə/skrinşot üçün istifadə olunur.
        var capIdx = Array.IndexOf(e.Args, "--capture-screens");
        if (capIdx >= 0)
        {
            var outDir = capIdx + 1 < e.Args.Length ? e.Args[capIdx + 1] : "screenshots";
            System.IO.Directory.CreateDirectory(outDir);

            // BAĞLANTI XƏTASI QEYDEDİCİSİ — yalnız çəkiliş rejimində.
            //
            // Ölü düymə (`Command="{Binding X}"` həll olunmur) heç bir yerdə xəta vermir:
            // WPF əmri sadəcə `null` qoyur və düymə sükutla işləmir. Yeganə maşın-oxunan
            // iz `PresentationTraceSources`-dadır və onun defolt səviyyəsi `Critical`-dır,
            // yəni bu xəbərdarlıq ÜMUMİYYƏTLƏ yazılmır. Çəkiliş bütün marşrutları ardıcıl
            // açdığı üçün bir qaçış BÜTÜN ekranların bağlantı qüsurlarını verir.
            _bindingErrors = KompasOS.UI.Services.BindingErrorRecorder.Attach();

            // Serilog qurulmadan davam edirik — capture mode Serilog-a ehtiyac duymur.
            _captureMode = outDir;

            // `--capture-tenant <guid>` — hansı şirkətin gözü ilə render edilsin.
            // Verilməsə Root (cross-tenant) sessiya qalır; bax `_captureTenantId` şərhi.
            var tenIdx = Array.IndexOf(e.Args, "--capture-tenant");
            if (tenIdx >= 0 && tenIdx + 1 < e.Args.Length
                && Guid.TryParse(e.Args[tenIdx + 1], out var capTenant)
                && capTenant != Guid.Empty)
            {
                _captureTenantId = capTenant;
            }

            // `--capture-size <en>x<hündürlük>` — dar pəncərə tərtibatını yoxlamaq üçün.
            var sizeIdx = Array.IndexOf(e.Args, "--capture-size");
            if (sizeIdx >= 0 && sizeIdx + 1 < e.Args.Length)
            {
                var parts = e.Args[sizeIdx + 1].Split('x', 'X');
                if (parts.Length == 2
                    && int.TryParse(parts[0], out var capW) && capW >= 480
                    && int.TryParse(parts[1], out var capH) && capH >= 360)
                {
                    _captureSize = (capW, capH);
                }
            }

            // `--press-buttons` — hər düyməni bas və bazadakı izini ölç.
            // `--press-twice` — hər əmri sürətlə İKİ dəfə işə salır (dublikat axtarışı).
            _pressTwice = Array.IndexOf(e.Args, "--press-twice") >= 0;

            if (Array.IndexOf(e.Args, "--press-buttons") >= 0)
            {
                // Modal dialoq dispatcher-i bloklayardı — audit rejimində mətn yazılır,
                // pəncərə açılmır (bax `KompasDialog.AutoDismissForAudit`).
                Views.Shared.KompasDialog.AutoDismissForAudit = true;
            }

            // `--capture-role <rol>` — gəzintinin aparılacağı rol (bax `_captureRole`).
            var roleIdx = Array.IndexOf(e.Args, "--capture-role");
            if (roleIdx >= 0 && roleIdx + 1 < e.Args.Length
                && Enum.TryParse<KompasOS.Core.Domain.Auth.SystemRole>(
                    e.Args[roleIdx + 1], ignoreCase: true, out var capRole))
            {
                _captureRole = capRole;
            }

            // `--capture-actor <guid>` — REAL işçi ID-si; bax `_captureActorId` şərhi.
            var actIdx = Array.IndexOf(e.Args, "--capture-actor");
            if (actIdx >= 0 && actIdx + 1 < e.Args.Length
                && Guid.TryParse(e.Args[actIdx + 1], out var capActor)
                && capActor != Guid.Empty)
            {
                _captureActorId = capActor;
            }
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(
                path: Path.Combine(logDir, "kompasos-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                shared: true)
            .Enrich.WithProperty("Application", "KompasOS")
            .CreateLogger();

        _host = Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices((_, services) =>
            {
                var machineKey = GetMachineKey();

                // Konfiqurasiya + təhlükəsizlik
                // FAZA 6 / K-07: `machineKey` ARTIQ ŞİFRƏLƏMƏ AÇARI DEYİL — yalnız köhnə (v1)
                // faylı bir dəfə açıb DPAPI-əsaslı v2 formatına köçürmək üçün ötürülür.
                // Bax `ConfigManager` və `ConfigMasterKey` sənədləri.
                // KONKRET tip də qeyd olunur: `IConfigManager` portunda QƏSDƏN `SaveAsync`
                // yoxdur (o, demək olar yalnız-oxudur), onboarding servisi isə məhz sirr
                // yazır. İki qeydiyyat EYNİ nüsxəni qaytarır — `NpgsqlDataSourceProvider.For`
                // hovuzu obyekt kimliyinə görə keşləyir, iki ayrı nüsxə iki ayrı hovuz demək olardı.
                services.AddSingleton<ConfigManager>(sp => new ConfigManager(
                    configPath, machineKey, keyFilePath: null,
                    log: sp.GetService<Microsoft.Extensions.Logging.ILogger<ConfigManager>>()));
                services.AddSingleton<IConfigManager>(sp => sp.GetRequiredService<ConfigManager>());

                // ═══ Y-15 / Y-20 — MƏRKƏZİ POSTGRES HOVUZU ═══
                // Əvvəl hər repozitoriya ÖZ `NpgsqlDataSource`-unu qururdu: 91 nöqtə / 55 fayl,
                // hər biri 100 bağlantıya qədər. Supabase pooler sessiya limiti dolurdu və
                // növbəti sorğu hovuz taymautuna (15 s) qədər bloklanırdı — «tətbiq get-gedə
                // yavaşlayır və donur» simptomunun mexanizmi məhz bu idi.
                //
                // `For(...)` repozitoriyaların onsuz da işlətdiyi EYNİ nüsxəni qaytarır (o,
                // `IConfigManager` obyektinə bağlıdır). Bu qeydiyyatın üç məqsədi var:
                // loglamanı qoşmaq, bağlanmada hovuzu drain etmək, və yeni kodun provayderi
                // normal DI ilə ala bilməsi.
                services.AddSingleton<KompasOS.Infrastructure.Database.INpgsqlDataSourceProvider>(sp =>
                    KompasOS.Infrastructure.Database.NpgsqlDataSourceProvider.For(
                        sp.GetRequiredService<IConfigManager>(),
                        sp.GetRequiredService<ILoggerFactory>()));

                // Blocker #13 — bağlantı quraşdırması artıq YALNIZ CLI-dən deyil.
                // Bərpa ekranı (Ctrl+Shift+K) eyni servisi çağırır; hovuz ötürülür ki,
                // yeni DSN restart gözləmədən qüvvəyə minsin.
                // Miqrasiya runner-i QOŞULUR: DSN verildikdən sonra sxem AVTOMATİK qurulur
                // (bax `OnboardingConfigService.ProvisionSchemaAsync`). Onsuz operator boş
                // bazada açılan, lakin heç kimin login ola bilmədiyi proqram alırdı.
                services.AddSingleton<Core.Interfaces.IOnboardingConfigService>(sp =>
                    new KompasOS.Infrastructure.Security.OnboardingConfigService(
                        sp.GetRequiredService<ConfigManager>(),
                        sp.GetRequiredService<KompasOS.Infrastructure.Database.INpgsqlDataSourceProvider>(),
                        sp.GetService<Microsoft.Extensions.Logging.ILogger<KompasOS.Infrastructure.Security.OnboardingConfigService>>(),
                        new KompasOS.Infrastructure.Database.SqlMigrationRunner(
                            sp.GetRequiredService<IConfigManager>(),
                            sp.GetService<Microsoft.Extensions.Logging.ILogger<KompasOS.Infrastructure.Database.SqlMigrationRunner>>()
                                ?? NullLogger<KompasOS.Infrastructure.Database.SqlMigrationRunner>.Instance),
                        migrationsDirectory: null,
                        // Pepper keşi config yazıldıqdan SONRA yenilənməlidir — onsuz
                        // sihirbazın yaratdığı ilk hesab HEÇ VAXT login ola bilmir
                        // (bax `Argon2PinHasher.ReloadAsync` şərhi).
                        pinHasher: sp.GetRequiredService<Core.Interfaces.IPinHasher>(),
                        // Quraşdırma paketi və yeni-pepper qapısı (2026-09-28) — bax OnboardingConfigService.
                        cipher: sp.GetRequiredService<KompasOS.Infrastructure.Security.SecretCipher>(),
                        existingCredentials: KompasOS.Infrastructure.Security.OnboardingConfigService.HasExistingCredentialsAsync));

                // Nüsxədən bərpa — Bərpa ekranı (login-siz) və `--restore-backup` CLI eyni mühərriki
                // işlədir. Mühərrik yalnız hədəf bazaya yazır; config-ə keçid onboarding-dən keçir.
                services.AddSingleton<Core.Interfaces.IBackupRestore>(sp =>
                    new KompasOS.Infrastructure.Backup.TenantRestoreService(sp.GetRequiredService<ILoggerFactory>()));

                // Xarici sistemlər — CSHARP-1 baseline stub-ları. Real impl-lər sonrakı fazalarda əvəz olunur.
                services.AddSingleton<ISupabaseService, SupabaseService>();
                // Python `_resolve_startup_route` ekvivalenti — splash-dan sonra SchemaMissing /
                // SetupWizard / Login / ConfigMissing qərarını verir.
                services.AddSingleton<IStartupRouteResolver, KompasOS.Infrastructure.Database.PostgresStartupRouteResolver>();
                // Python `AdminLoginUseCase.login(username, password)` ekvivalenti —
                // səhər gündəlik ilk giriş üçün account authentication.
                services.AddSingleton<IPasswordAuthenticator, KompasOS.Infrastructure.Security.Argon2PasswordAuthenticator>();
                // Y-06 — SEC-011 sessiya müddəti idarəsi. RAM impl (`InMemorySessionManager`)
                // SİLİNDİ: o, proses yaddaşında saxlayırdı, yəni çoxterminallı
                // mühitdə uzaqdan ləğv mümkün deyildi və müddətlər sabit kodlanmışdı.
                // `PersistentSessionManager` vəziyyəti `kompasos.auth_sessions`-da saxlayır,
                // müddətləri `system_limits`-dən oxuyur, vaxtı `IServerClock`-dan alır.
                services.AddSingleton<IAuthSessionStore, KompasOS.Infrastructure.Database.SupabaseAuthSessionStore>();
                services.AddSingleton<ISessionManager, KompasOS.Infrastructure.Security.PersistentSessionManager>();
                // Sessiyanın ÖMRÜ (login-də başlat, aktivliyi ötür, müddət bitəndə xəbər ver).
                services.AddSingleton<KompasOS.UI.Services.ISessionLifecycle,
                    KompasOS.UI.Services.SessionLifecycleService>();
                // SEC-01/SEC-05: kiosk terminal PIN throttle + MachineIdentityHash.
                services.AddSingleton<IMachineIdentity, KompasOS.Infrastructure.Security.WindowsMachineIdentity>();
                services.AddSingleton<IPinThrottle, KompasOS.Infrastructure.Security.InMemoryPinThrottle>();
                // CLAUDE.md data-sync tələbi — offline SQLite buffer (%ProgramData%\KompasOS\offline.db)
                services.AddSingleton<IOfflineBuffer, KompasOS.Infrastructure.Persistence.SqliteOfflineBuffer>();
                // Buferi arxa fonda boşaldan servis. Bunsuz `SqliteOfflineBuffer`-ə yazılanlar
                // HEÇ VAXT sinxronlaşmırdı — `ListPendingAsync`/`MarkSyncedAsync` layihədə heç
                // yerdən çağırılmırdı, yəni şəbəkə kəsiləndə yazılan davamiyyət hadisələri
                // şəbəkə qayıtdıqdan sonra da itmiş qalırdı.
                services.AddHostedService<KompasOS.Infrastructure.Persistence.OfflineBufferDrainService>();
                // Y-48: Postgres tərəfindəki `offline_buffer` cədvəlini boşaldan worker.
                // Əvvəl `FlushAsync` yalnız `flush_requested_at` yazıb MÖVCUD OLMAYAN bir
                // prosesə güvənirdi — DB keçidi «N yazı sinxronlaşdırıla bilmədi» ilə əbədi
                // dayanırdı. Bu, LOKAL SQLite buferi deyil (yuxarıdakı sətir onudur).
                services.AddHostedService<KompasOS.Infrastructure.Persistence.PostgresOfflineBufferWorker>();
                // Balans sətirlərini AÇAN proses: köçürmə hesablanırdı, lakin nəticəni
                // heç kim yazmırdı — il dönümündə istifadə edilməmiş günlər keçmirdi və
                // yeni ildə sətir ümumiyyətlə yaranmırdı.
                services.AddHostedService<KompasOS.Infrastructure.Persistence.AnnualLeaveProvisioningWorker>();
                // STEP 2 TAYMAUT ESKALASİYASI. `LeaveRequest.EscalateTimeout` tam yazılmışdı,
                // lakin produksiyada onu HEÇ KİM çağırmırdı: `TIMEOUT_ESCALATED` əlçatmaz
                // vəziyyət idi, ona görə kamera operatoru olmayanda HR_Admin/CEO təsdiq edə
                // bilmirdi və işçinin açıq icazəsi əbədi qalırdı.
                services.AddHostedService<KompasOS.Infrastructure.Persistence.LeaveVerificationEscalationWorker>();
                // «İCAZƏSİZ QAYIB» aşkarlanması (SPEC `detect_absences`). Sütunu OXUYAN
                // yerlər var idi (aylıq hesabat, işçi-itkisi riski), YAZAN isə yox — 10 gün
                // işə çıxmayan işçi HR-ə «0 icazəsiz qayıb» kimi görünürdü.
                services.AddSingleton<KompasOS.Core.Interfaces.IAbsenceDetectionStore,
                    KompasOS.Infrastructure.Database.SupabaseAbsenceDetectionStore>();
                services.AddSingleton<KompasOS.Core.UseCases.DetectAbsencesUseCase>();
                services.AddHostedService<KompasOS.Infrastructure.Persistence.UnauthorizedAbsenceDetectionWorker>();
                // İstisna motorunun DATA qatı. Əvvəl `IExceptionRepository`-nin src/ altında
                // HEÇ BİR implementasiyası yox idi (yalnız interfeys + bir test-double), ona
                // görə `ExceptionEngineUseCase` qurula bilmirdi. Bu, aşağıdakı worker-i
                // resolve olunmaz edirdi və `IHost.StartAsync()`-i tamamilə DAYANDIRIRDI —
                // yəni tək çatışmayan adapter BÜTÜN arxa-fon qatını söndürürdü.
                services.AddSingleton<KompasOS.Core.Interfaces.IExceptionRepository,
                    KompasOS.Infrastructure.Database.SupabaseExceptionRepository>();
                services.AddSingleton<KompasOS.Core.Application.Exceptions.ExceptionEngineUseCase>();
                // Aşkarlama qaydalarını İŞLƏDƏN proses: Y-34 reyestri və Y-10 qaydası
                // yazılmışdı, lakin RunRulesAsync-i çağıran heç nə yox idi.
                services.AddHostedService<KompasOS.Infrastructure.Exceptions.ExceptionDetectionWorker>();
                // PIN yoxlayıcısı — Python `PinHandshakeUseCase` portu (Argon2 verify + PinThrottle
                // + MachineIdentity). «Şəxsi kabinet»in fasilə axını (MyDayViewModel) işlədir.
                // Ayrıca kiosk terminalı (KioskWindow / --kiosk) 2026-09-27-də SİLİNDİ — sahibin
                // qərarı: «kiosk terminalı lazım deyil»; kiosk funksiyaları «Şəxsi kabinet»dədir.
                services.AddSingleton<IKioskPinAuthenticator, KompasOS.Infrastructure.Security.Argon2KioskPinAuthenticator>();
                // Task #221 mərhələ 4 — kiosk işçi ana ekranının 8 kartını REAL mənbələrdən
                // doldurur (əvvəl hər işçiyə eyni uydurma «1 cərimə · 25 ₼» göstərilirdi).
                // Stateless-dir, ona görə singleton; mənbələri IServiceProvider-dən lazım
                // olduqda çözür ki, qeydiyyatdan keçməmiş port kartda SƏBƏB kimi görünsün.
                services.AddSingleton<KompasOS.UI.Services.Kiosk.EmployeeHomeDataLoader>();
                // K-17: işçi ana ekranının YAZMA əməliyyatları (məzuniyyət sorğusu, açıq
                // növbə götürmə/buraxma, tapşırıq sübutu). Loader oxuyur, bu yazır.
                services.AddSingleton<KompasOS.UI.Services.Kiosk.IEmployeeSelfServiceActions, KompasOS.UI.Services.Kiosk.EmployeeSelfServiceActions>();
                // Y-11 — REAL Postgres reyestri. Əvvəl burada `InMemoryEmployeeRepository`
                // (fail-open stub) qeydiyyatdan keçirdi: `UserManagementUseCase`,
                // `BulkOperationsUseCase`, `PerformanceReviewsUseCase` və
                // `DashboardLayoutUseCase` produksiyada BOŞ `ConcurrentDictionary` üzərində
                // işləyirdi — yeni işçi yaradılırdı, proses bağlananda itirdi; mövcud işçi
                // isə heç vaxt tapılmırdı və axınlar sükutla «işçi yoxdur» qoluna düşürdü.
                // İmplementasiya (`SupabaseEmployeeRepository`) tam yazılmışdı, sadəcə
                // qoşulmamışdı.
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeRepository,
                    KompasOS.Infrastructure.Database.SupabaseEmployeeRepository>();
                // Y-27 — davamiyyət qeydlərinin REAL portu. Əvvəl `IAttendanceRepository`-nin
                // heç bir implementasiyası yox idi: `AssessLateness`, `MarkUnauthorizedAbsence`
                // və `EscalateTimeout` — üçü də tam yazılmış domen məntiqi — produksiyada
                // HEÇ VAXT icra olunmurdu.
                services.AddSingleton<KompasOS.Core.Interfaces.IAttendanceRepository,
                    KompasOS.Infrastructure.Database.SupabaseAttendanceRepository>();
                // Y-24/Y-25 — icazə kvotası: gündəlik fasilə sayğacı (daily_break_usage),
                // aylıq icazə cəmi (leave_requests.total_minutes) və filialın saat qurşağı.
                // Bu port qoşulmadan LUNCH_BREAK_DAILY_COUNT / TEA_BREAK_DAILY_COUNT /
                // MONTHLY_LEAVE_MINUTES_LIMIT parametrləri ölü qalırdı.
                services.AddSingleton<KompasOS.Core.Interfaces.ILeaveQuotaReader,
                    KompasOS.Infrastructure.Database.SupabaseLeaveQuotaReader>();
                // Eyni nüsxə qurşaq portu kimi də verilir: «mağazanın günü» sualı yalnız
                // kvota sayğacına aid deyil (növbə dəyişmə sorğusunun «bugün»ü də ondandır).
                services.AddSingleton<KompasOS.Core.Interfaces.IStoreTimeZoneReader>(
                    sp => sp.GetRequiredService<KompasOS.Core.Interfaces.ILeaveQuotaReader>());
                // Vaxt ölçmə — Python attendance_events cədvəlinə yazan Postgres logger
                // (fail-open: cədvəl yoxdursa app log-a düşür, tətbiq çökmür).
                services.AddSingleton<KompasOS.Core.Interfaces.IAttendanceEventLogger,
                    KompasOS.Infrastructure.Database.PostgresAttendanceEventLogger>();
                services.AddSingleton<IPermissionService, SupabasePermissionService>(); // CSHARP-2: real
                services.AddSingleton<ISessionService, SessionServiceStub>();

                // CSHARP-3 (yenilənmiş prompt): ONNX Face Control
                var modelsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "models");
                // Kamera cihazı sadalayıcı + seçim yaddaşı — CameraPickerView burdan oxuyur,
                // CameraManager isə açılışda saxlanmış indeksi bu store-dan götürür.
                services.AddSingleton<KompasOS.Core.Domain.Devices.ICameraDeviceEnumerator,
                    KompasOS.Infrastructure.Camera.WindowsCameraDeviceEnumerator>();
                services.AddSingleton<KompasOS.Core.Domain.Devices.ICameraSelectionStore,
                    KompasOS.Infrastructure.Camera.FileCameraSelectionStore>();
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.CameraManager>(sp =>
                    new KompasOS.Infrastructure.FaceControl.CameraManager(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.CameraManager>>(),
                        sp.GetRequiredService<KompasOS.Core.Domain.Devices.ICameraSelectionStore>()));
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.FaceEncoder>(sp =>
                    new KompasOS.Infrastructure.FaceControl.FaceEncoder(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.FaceEncoder>>(), modelsDir));
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>(sp =>
                    new KompasOS.Infrastructure.FaceControl.AntiSpoofingService(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>>(), modelsDir));
                // Y-10 SWAP: üz vəziyyəti RAM-da idi — etalon vektor HEÇ YERƏ yazılmırdı
                // (yəni heç kim qeydiyyatlı sayılmırdı) və uyğunsuzluq sayğacı/kilid müddəti
                // proqram YENİDƏN BAŞLADILDIQDA sıfırlanırdı: kilidi aşmaq üçün tətbiqi
                // bağlayıb açmaq kifayət idi.
                services.AddSingleton<KompasOS.Infrastructure.Security.SecretCipher>(
                    _ => KompasOS.Infrastructure.Security.SecretCipher.Default());
                services.AddSingleton<KompasOS.Infrastructure.Database.SupabaseFaceEnrollmentStore>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFaceEnrollmentWriter>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseFaceEnrollmentStore>());
                services.AddSingleton<KompasOS.Core.Interfaces.IFaceEnrollmentDirectory>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseFaceEnrollmentStore>());
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.IFaceState,
                    KompasOS.Infrastructure.Database.SupabaseFaceState>();
                // #15/#28 — ÜZ-TANIMA HƏDLƏRİ ARTIQ ROOT PARAMETRİDİR.
                // Əvvəl `FaceControlPolicy` DI-də ÜMUMİYYƏTLƏ qeyd olunmurdu, opsional
                // konstruktor parametri həmişə `null` gəlirdi və hər iki servis sabit
                // `Default`-u işlədirdi. Nəticədə doqquz `FACE_*` açarının heç biri
                // oxunmurdu: operator həssaslığı dəyişirdi, qərar yolu köhnə sabiti işlədirdi.
                services.AddSingleton(sp => new KompasOS.Infrastructure.FaceControl.FaceVerificationService(
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.CameraManager>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.FaceEncoder>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.IFaceState>(),
                    sp.GetRequiredService<KompasOS.Core.UseCases.IAuditLog>(),
                    sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.FaceVerificationService>>(),
                    policy: null,   // ← policy DB-dən oxunur, sabit verilmir
                    limits: sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>()));
                services.AddSingleton(sp => new KompasOS.Infrastructure.FaceControl.FaceEnrollmentService(
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.CameraManager>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.FaceEncoder>(),
                    sp.GetRequiredService<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>(),
                    sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.FaceEnrollmentService>>(),
                    policy: null,
                    limits: sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>()));
                // Y-10: qeydiyyat servisi TAM yazılmışdı, lakin ÇAĞIRANI yox idi — bu adapter
                // onu Core portuna bağlayır.
                services.AddSingleton<KompasOS.Core.Interfaces.IFaceCaptureService,
                    KompasOS.Infrastructure.FaceControl.OnnxFaceCaptureService>();
                services.AddSingleton<IFaceControlService, KompasOS.Infrastructure.FaceControl.OnnxFaceControlService>();

                // Camera picker — DI ilə hər dəfə yeni instans (preview üçün öz CameraManager-ini
                // qurur, view Unloaded-də dispose etsin — singleton edilsə handle sızması olar).
                services.AddTransient<KompasOS.UI.ViewModels.Camera.CameraPickerViewModel>();
                services.AddTransient<KompasOS.UI.Views.Camera.CameraPickerView>();
                // Kamera operatorunun TƏSDİQ NÖVBƏSİ — 3 addımlı icazə axınının 3-cü addımı.
                // Bu ekrandan əvvəl `LeaveVerificationUseCase` DI-da mövcud idi, lakin HEÇ BİR
                // UI onu çağırmırdı — yəni gecikmə cəriməsi real istifadəçi tərəfindən
                // yaradıla bilmirdi (bax ViewModel başlığı).
                services.AddTransient<KompasOS.UI.ViewModels.Camera.LeaveVerificationQueueViewModel>();
                services.AddTransient<KompasOS.UI.Views.Camera.LeaveVerificationQueueView>();
                // STEP C — səhər check-in təsdiq növbəsi. Əvvəl bu ekran ÜMUMİYYƏTLƏ yox idi:
                // `MorningCheckInUseCase`/`AttendanceApprovalUseCase` DI-da qeydiyyatlı olsa da
                // heç bir View onları resolve etmirdi, yəni `attendance_records` heç vaxt
                // dolmur, gecikmə cəriməsi isə ölü kod olaraq qalırdı.
                services.AddTransient<KompasOS.UI.ViewModels.Attendance.AttendanceApprovalQueueViewModel>();
                services.AddTransient<KompasOS.UI.Views.Attendance.AttendanceApprovalQueueView>();

                // Gündəlik tabel — Mağaza Menecerinin ƏSAS gündəlik işi.
                // Aqreqat (`DailyAttendanceSheet`) və portları mövcud idi, lakin ARADA heç nə
                // yox idi: nə repo, nə use case, nə ekran. Sistem tabeli modelləşdirir, amma
                // heç vaxt YARATMIRDI.
                services.AddSingleton<KompasOS.Core.Interfaces.IDailyAttendanceSheetRepository,
                    KompasOS.Infrastructure.Database.SupabaseDailyAttendanceSheetRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IAttendanceFactProvider,
                    KompasOS.Infrastructure.Database.SupabaseAttendanceFactProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.DailyAttendanceSheetUseCase>();
                services.AddTransient<KompasOS.UI.ViewModels.Attendance.DailyAttendanceSheetViewModel>();
                services.AddTransient<KompasOS.UI.Views.Attendance.DailyAttendanceSheetView>();

                // Filial (mağaza) reyestri — mağaza YALNIZ ilk-açılış sihirbazında yaradıla
                // bilirdi; quraşdırmadan sonra yeni filial açmaq üçün nə port, nə use case,
                // nə də ekran vardı (bazaya əl ilə INSERT tələb olunurdu).
                services.AddSingleton<KompasOS.Core.Interfaces.IStoreRepository,
                    KompasOS.Infrastructure.Database.SupabaseStoreRepository>();
                // Filial başına tələb olunan işçi sayı — `011-store-staffing.sql`.
                // Adapter sxem-adaptivdir: miqrasiya hələ tətbiq olunmayıbsa oxu boş
                // qayıdır, yazma isə AÇIQ səbəblə rədd edilir.
                services.AddSingleton<KompasOS.Core.Interfaces.IStoreStaffingRepository,
                    KompasOS.Infrastructure.Database.SupabaseStoreStaffingRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.StoreManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.CameraOperatorAssignmentUseCase>();
                services.AddTransient<KompasOS.UI.ViewModels.Stores.StoreManagementViewModel>();
                services.AddTransient<KompasOS.UI.Views.Stores.StoreManagementView>();

                // CSHARP-3: PIN + 2FA + audit real impl-ləri
                services.AddSingleton<IPinHasher, KompasOS.Infrastructure.Security.Argon2PinHasher>();
                services.AddSingleton<KompasOS.Core.UseCases.ITotpVerifier, KompasOS.Infrastructure.Security.TotpVerifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IEmployeeCredentialsStore, KompasOS.Infrastructure.Database.SupabaseEmployeeCredentialsStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IAuditLog, KompasOS.Infrastructure.Database.SupabaseAuditLog>();
                services.AddSingleton<KompasOS.Core.UseCases.PinAuthUseCase>();
                services.AddSingleton<IAuthService, AuthServiceStub>();

                // ─────────────────────────────────────────────────────────────────
                // İcazə (leave) + illik məzuniyyət + növbə planlaması.
                //
                // QEYD: `ILeaveRequestRepository` və `IAnnualLeaveRepository` üçün
                // layihədə HEÇ BİR impl yox idi, ona görə `LeaveVerificationUseCase`
                // (cərimə yaradan 3-addımlı ƏSAS axın) və `AnnualLeaveUseCase` DI-yə
                // ümumiyyətlə qeydiyyatdan keçə bilmirdi — yəni tətbiqdə əlçatan deyildi.
                // ARTIQ Postgres-ə bağlıdır (aşağıya bax) — RAM impl-ləri testlərdə qalır.
                // ─────────────────────────────────────────────────────────────────
                // SWAP: `leave_requests` CLAUDE.md-də AÇIQ AUDİT-KRİTİKdir — RAM-da saxlanması
                // 3-addımlı icazə axınının (cərimə mənbəyi) hər restartda itməsi demək idi.
                services.AddSingleton<KompasOS.Core.Interfaces.ILeaveRequestRepository,
                    KompasOS.Infrastructure.Database.SupabaseLeaveRequestRepository>();
                // SWAP: illik məzuniyyət balansı — RAM defoltu (21 gün) hər açılışda sıfırlanırdı,
                // yəni işçi eyni günləri təkrar-təkrar xərcləyə bilirdi.
                services.AddSingleton<KompasOS.Core.Interfaces.IAnnualLeaveRepository,
                    KompasOS.Infrastructure.Database.SupabaseAnnualLeaveRepository>();
                services.AddSingleton<KompasOS.Core.Application.Leaves.LeaveVerificationUseCase>();
                // Y-28: hüquq hesablayıcısı — doqquz `ANNUAL_LEAVE_*` Root parametrini oxuyan
                // YEGANƏ yer. `AnnualLeaveUseCase` onu MƏCBURİ aslılıq kimi alır, yoxsa təsdiq
                // anında çıxılacaq gün sayı yenə çağırandan gələrdi.
                // Rəsmi bayram təqvimi — WORKING_DAYS sayımı bayram gününü balansdan
                // çıxarmasın deyə. Cədvəl yoxdursa boş dəst qaytarır (istisna ATMIR):
                // bayramsız hesablama yenə düzgündür, sadəcə işçiyə az əlverişlidir.
                services.AddSingleton<KompasOS.Infrastructure.Database.SupabaseHolidayCalendar>();
                services.AddSingleton<KompasOS.Core.Interfaces.IHolidayCalendar>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseHolidayCalendar>());
                // Yazı portu OXU portundan AYRIDIR: hesablama qatının bayram yazmaq
                // imkanı olmamalıdır (eyni sinif, iki dar müqavilə).
                services.AddSingleton<KompasOS.Core.Interfaces.IHolidayCalendarWriter>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseHolidayCalendar>());
                services.AddSingleton<KompasOS.Core.UseCases.HolidayCalendarUseCase>();
                services.AddSingleton<KompasOS.Core.Application.AnnualLeave.AnnualLeaveEntitlementService>();
                services.AddSingleton<KompasOS.Core.Application.AnnualLeave.AnnualLeaveUseCase>();

                // Növbə planlaması + dəyişmə (Python `shift_scheduling.py` portu).
                // `ShiftSwapUseCase`-ə `planning` MÜTLƏQ ötürülməlidir — əks halda təsdiq
                // matrisi yeniləmir (bölmə 3 qaydası) və audit `swap.approve.matrix_skipped` yazır.
                // SWAP: Shift Matrix planı — RAM-da olması hər açılışda bütün növbə cədvəlinin
                // itməsi demək idi (gecikmə hesablanması plana bağlıdır).
                services.AddSingleton<KompasOS.Core.Application.Shifts.IShiftPlanningRepository,
                    KompasOS.Infrastructure.Database.SupabaseShiftPlanningRepository>();
                // SWAP: növbə dəyişmə sorğuları — təsdiq/rədd qərarı audit izi tələb edir.
                services.AddSingleton<KompasOS.Core.Interfaces.IShiftSwapRepository,
                    KompasOS.Infrastructure.Database.SupabaseShiftSwapRepository>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.IShiftConflictNotifier,
                    KompasOS.Infrastructure.Database.InMemoryShiftConflictNotifier>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.IWorkModeScheduleReader,
                    KompasOS.Infrastructure.Database.InMemoryWorkModeScheduleReader>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.IShiftSwapNotifier,
                    KompasOS.Infrastructure.Database.InMemoryShiftSwapNotifier>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.IFeatureModuleToggles,
                    // #35 — ƏVVƏL `InMemoryFeatureModuleToggles` idi: vəziyyət RAM-da saxlanılırdı
                    // (proses bağlananda itirdi) və onu dolduran `Set(...)` metodunu heç kim
                    // çağırmırdı — yəni lüğət HƏMİŞƏ boş, hər modul HƏMİŞƏ açıq idi. Admin
                    // `feature_toggles` cədvəlində modulu söndürsə də proqram onu görmürdü.
                    KompasOS.Infrastructure.Database.SupabaseFeatureModuleToggles>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.ShiftPlanningUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Shifts.ShiftSwapUseCase>();

                // Dual-control deadlock guard (Python `dual_control_guard.py` portu).
                // Dual-control tələb edən icazə flag-inin SONUNCU sahibi silindikdə sistem
                // "deadlock"-a düşür (heç kim heç nəyi təsdiq edə bilmir). Guard bloklamır —
                // XƏBƏRDARLIQ verir və audit/security event yazır (tenant qurulmasının ilk
                // anında təsdiqçi olmur, sərt bloklama quraşdırmanı mümkünsüz edərdi).
                // SWAP (backend audit): `InMemoryFlagHolderCounter` istehsalatda HƏMİŞƏ 0
                // qaytarırdı — onun sayğacını dolduran `SetHolderCount` yalnız testlərdən
                // çağırılır. Nəticədə deadlock guard hər dəfə «daşıyıcı yoxdur» görürdü:
                // xəbərdarlıq həqiqi vəziyyətə deyil, boş RAM lüğətinə əsaslanırdı və
                // audit sətrinə YANLIŞ sayğac düşürdü.
                services.AddSingleton<KompasOS.Core.UseCases.IFlagHolderCounter,
                    KompasOS.Infrastructure.Database.SupabaseFlagHolderCounter>();
                services.AddSingleton<KompasOS.Core.UseCases.IDeadlockGuardNotifier,
                    KompasOS.Infrastructure.Database.InMemoryDeadlockGuardNotifier>();
                // SWAP (backend audit): təhlükəsizlik hadisələri RAM növbəsinə yazılırdı,
                // yəni `kompasos.security_events` cədvəli əbədi boş qalır və proses
                // bağlananda hadisələr itirdi. Təhlükəsizlik izi məhz davamlı olmalıdır.
                services.AddSingleton<KompasOS.Core.UseCases.ISecurityEventRecorder,
                    KompasOS.Infrastructure.Database.SupabaseSecurityEventRecorder>();
                services.AddSingleton<KompasOS.Core.UseCases.DualControlDeadlockGuardUseCase>();

                // Fövqəladə giriş (break-glass) — bütün adminlər kilidlənəndə yeganə yol.
                // ƏVVƏL: `IBreakGlassRepository`-nin produksiya implementasiyası YOX idi
                // (yalnız iki test double-ı) və `BreakGlassUseCase` DI-da ümumiyyətlə
                // qeydiyyatdan keçməmişdi — yəni CLAUDE.md-də sadalanan bu mexanizm tam
                // işləməz vəziyyətdə idi. İndi hər ikisi qoşulub.
                services.AddSingleton<KompasOS.Core.Interfaces.IBreakGlassRepository,
                                      KompasOS.Infrastructure.Database.SupabaseBreakGlassRepository>();
                services.AddSingleton<KompasOS.Core.Application.BreakGlass.BreakGlassUseCase>();

                // Faza 10.2: SystemLimits portu — DB-dən oxu + DefaultLimits fallback + 60s keş.
                services.AddSingleton<KompasOS.Core.Domain.Policies.ISystemLimits, KompasOS.Infrastructure.Database.SupabaseSystemLimits>();

                // FAZA 6 / K-08 — real NTP qatı. Bunlar olmadan `SystemClock` lokal OS saatını
                // «server vaxtı» kimi qaytarırdı və bütün `TimeTrustLevel.Untrusted` qapıları
                // ölü kod idi (cərimə operatorun dəyişdirə bildiyi saat üzərində hesablanırdı).
                services.AddSingleton<KompasOS.Infrastructure.Timekeeping.SntpClient>();
                services.AddSingleton<KompasOS.Infrastructure.Timekeeping.NtpTimeSource>();
                services.AddSingleton<KompasOS.Infrastructure.Timekeeping.INtpTimeSource>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Timekeeping.NtpTimeSource>());
                services.AddHostedService<KompasOS.Infrastructure.Timekeeping.NtpSyncWorker>();

                // CSHARP-4: iş axını use-case-ləri (attendance store hələ Supabase-ə bağlanmayıb — CSHARP-5 və ya sonrasında)
                services.AddSingleton<KompasOS.Core.UseCases.IServerClock, KompasOS.Infrastructure.Database.SystemClock>();

                // CSHARP-5: report exporter
                services.AddSingleton<KompasOS.Core.UseCases.IReportExporter, KompasOS.Infrastructure.Database.ClosedXmlReportExporter>();
                // Aylıq hüquqi hesabatlar (FAYL 1 davamiyyət / FAYL 2 premiya-cərimə).
                // `IReportExporter`-dən AYRIDIR: o, reflection ilə ixtiyari cədvəl yazır,
                // bu isə sabit sütun müqaviləsi olan sənəd yazır (bax sinif başlığı).
                services.AddSingleton<KompasOS.Core.Interfaces.IMonthlyReportWriter, KompasOS.Infrastructure.Reporting.ClosedXmlMonthlyReportWriter>();
                // Aylıq hesabatın FAKT mənbəyi. Yazıcıdan AYRI portdur: yazıcı sətirləri
                // fayla çevirir, bu isə sətirlərin RƏQƏMLƏRİNİ SQL aqreqatından oxuyur —
                // ikisi birləşsəydi hesabat məntiqi canlı Postgres olmadan test edilə bilməzdi.
                // Singleton: sinif `NpgsqlDataSource`-u və cədvəl-mövcudluğu keşini bir dəfə
                // qurur (SupabaseFineRepository ilə eyni naxış); transient hər ekran açılışında
                // yeni bağlantı hovuzu yaradardı.
                services.AddSingleton<KompasOS.Core.Interfaces.IMonthlyReportFactsProvider, KompasOS.Infrastructure.Database.SupabaseMonthlyReportFactsProvider>();

                // CSHARP-4/5/6/V2: store portları — bir qismi artıq Supabase-ə keçirilib.
                // SWAP: Morning Check-in (`attendance_records`) — davamiyyət audit-kritikdir,
                // RAM-da saxlanması gün ərzindəki bütün təsdiqlərin restartda itməsi idi.
                services.AddSingleton<KompasOS.Core.UseCases.IAttendanceStore, KompasOS.Infrastructure.Database.SupabaseAttendanceStore>();
                // #26 — `IPermissionFlowStore` + `PermissionRequestUseCase` üçlüyü QEYDİYYATDAN
                // ÇIXARILDI. Yeganə implementasiya yaddaşdadır (proses bağlananda itir) və axın
                // `LeaveVerificationUseCase` ilə əvəzlənib — bax həmin sinifin başlığı.
                // InMemory QALIR: `IShiftStore` (növbə başlat/bitir + handoff qeydi) üçün canlı
                // sxemada UYĞUN CƏDVƏL YOXDUR — `shift_assignments` PLAN cədvəlidir və
                // `chk_shift_mode` iş rejimi olmadan sətir yazmağa icazə vermir. Bax hesabat.
                services.AddSingleton<KompasOS.Core.UseCases.IShiftStore, KompasOS.Infrastructure.Database.InMemoryShiftStore>();
                // SİLİNDİ: `IFineRuleStore` + `IEmployeeSalaryStore` qeydiyyatları.
                // Bu portlar `FineCalculationUseCase` (maaşın faizi) modelinə aid idi;
                // model nə Python-da, nə canlı sxemdə mövcud deyildi və production
                // çağıranı yox idi — bax `InMemoryStores.cs`-dəki izah.
                // Cərimə növü kataloqu: `FineTypeCatalogItem` + `SupabaseCatalogRepository`.
                // Avtomatik gecikmə cəriməsi: `LatenessFinePolicy`.

                // SWAP: aylıq davamiyyət hesabatı — RAM impl HƏMİŞƏ boş siyahı qaytarırdı.
                services.AddSingleton<KompasOS.Core.UseCases.IAttendanceQueryStore, KompasOS.Infrastructure.Database.SupabaseAttendanceQueryStore>();
                // SWAP: `registered_devices` — lisenziya cihaz limiti RAM sayğacı ilə hər
                // restartda sıfırlanırdı, yəni limit faktiki olaraq tətbiq olunmurdu.
                services.AddSingleton<KompasOS.Core.UseCases.IDeviceStore, KompasOS.Infrastructure.Database.SupabaseDeviceStore>();
                // SWAP: üz vektorları `employees.face_embedding`-dən oxunur — RAM impl boş
                // enumerable qaytarırdı, yəni dublikat-üz aşkarlanması heç vaxt işləmirdi.
                services.AddSingleton<KompasOS.Core.UseCases.IEmbeddingStore, KompasOS.Infrastructure.Database.SupabaseEmbeddingStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorStore, KompasOS.Infrastructure.Database.InMemoryBehaviorStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IAppVersionStore, KompasOS.Infrastructure.Database.InMemoryAppVersionStore>();

                // Faza 10.3: Domain aqreqatı portları.
                // SWAP (InMemory → Supabase): cərimə AUDIT-KRİTİK datadır (CLAUDE.md) — RAM-da
                // saxlanması proqram bağlananda bütün cərimələrin itməsi demək idi.
                services.AddSingleton<KompasOS.Core.Interfaces.IFineRepository, KompasOS.Infrastructure.Database.SupabaseFineRepository>();
                // Y-30 — cərimə NƏŞRİNDƏN ƏVVƏLKİ saxlama qapıları.
                //
                // ⚠ BU İKİ SƏTİR OLMADAN düzəliş HƏRƏKƏTSİZDİR: `FineReviewUseCase` portları
                // opsional qəbul edir və `null` = köhnə davranış (dərhal nəşr). Yəni kod
                // yazılmış, testlər yaşıl, istehsalatda isə sübutsuz pul kəsintisi davam edərdi.
                //
                // «Yükləndi» şərti İKİ sütunun BİRLİKDƏ təsdiqidir: `evidence_upload_status`
                // TƏK BAŞINA kifayət etmir, çünki onun DB defoltu `'SYNCED'`-dir və cərimə
                // INSERT-i həmin sütunu yazmır — yəni şəkli hələ diskdə olan sətir də bazada
                // «sinxronlaşmış» görünür. `evidence_drive_file_id` isə YALNIZ baytlar Drive-a
                // getdikdən sonra doldurulur, ona görə müsbət sübutdur.
                services.AddSingleton<KompasOS.Core.UseCases.IFineEvidenceSyncReader,
                    KompasOS.Infrastructure.Database.SupabaseFineEvidenceSyncReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IFineReviewEmployeeStatusReader,
                    KompasOS.Infrastructure.Database.SupabaseFineReviewEmployeeStatusReader>();

                // ─────────────────────────────────────────────────────────────
                // KİOSK «İŞÇİ ANA EKRANI» — 8 kartın MƏNBƏYİ.
                //
                // Bu altı port üçün əvvəl YALNIZ test double-ları vardı və heç biri DI-də
                // qeydiyyatdan keçmirdi: nəticədə kiosk kartları ya boş qalır, ya da (daha
                // pisi) uydurma rəqəm göstərirdi. `EmployeeHomeDataLoader` hər kartı ayrıca
                // try/catch ilə yükləyir, ona görə birinin çatışmazlığı qalanını boş qoymur —
                // amma port qeydiyyatdan keçməsə kart SƏBƏBLƏ birlikdə boş görünür.
                //
                // Hamısı Singleton: hər sinif `NpgsqlDataSource`-u bir dəfə qurur
                // (SupabaseFineRepository ilə eyni naxış); transient hər PIN girişində yeni
                // bağlantı hovuzu yaradardı.
                // ─────────────────────────────────────────────────────────────
                // «Filial köçürmə sorğusu» kartı + EmployeeTransferUseCase.
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeTransferRepository,
                    KompasOS.Infrastructure.Database.SupabaseEmployeeTransferRepository>();
                // Use-case-in ÖZÜ qeydiyyatdan keçməmişdi: yalnız anbar yazılmışdı. Nəticədə
                // `EmployeeSelfServiceActions` (kioskdakı köçürmə kartı) ilk resolve anında
                // «Unable to resolve service» ilə çökürdü. Skrinşot aləti bunu üzə çıxardı.
                services.AddSingleton<KompasOS.Core.Application.Employees.EmployeeTransferUseCase>();
                // «Açıq növbələr» kartı. `TryClaimAsync` şərti UPDATE-dir — «ilk basan qazanır»
                // yarışının qapağı DB sətrindədir, tətbiq tərəfində deyil.
                services.AddSingleton<KompasOS.Core.Interfaces.IOpenShiftRepository,
                    KompasOS.Infrastructure.Database.SupabaseOpenShiftRepository>();
                // «Elanlar» kartı — `AnnouncementUseCase` store-scoping və görünmə pəncərəsini
                // İKİNCİ qat kimi domendə də tətbiq edir (SQL-dəki süzgəc silinmir).
                services.AddSingleton<KompasOS.Core.Interfaces.IAnnouncementRepository,
                    KompasOS.Infrastructure.Database.SupabaseAnnouncementRepository>();
                services.AddSingleton<KompasOS.Core.Application.Announcements.AnnouncementUseCase>();
                // «Yaxınlaşan günlər» — ad günləri. Mənbə `kompasos.employees.date_of_birth`-dir,
                // ayrıca cədvəl YOXDUR. `AnnouncementUseCase` bu portu OPSİONAL qəbul edir: elanlar
                // onsuz da işləyir, sadəcə ad günü bölməsi səbəbi mətn kimi göstərir.
                services.AddSingleton<KompasOS.Core.Interfaces.IBirthdayDirectory,
                    KompasOS.Infrastructure.Database.SupabaseBirthdayDirectory>();
                // Başlıqdakı zəng — `kompasos.notifications` cədvəlinin oxu yolu. Bu portdan
                // əvvəl düymə tamamilə dekorativ idi (`UnreadCount` sabit 0).
                services.AddSingleton<KompasOS.Core.Interfaces.INotificationInbox,
                    KompasOS.Infrastructure.Database.SupabaseNotificationInbox>();
                // «Tapşırıqlar» kartı — `ListOpenForAssigneeAsync` YALNIZ işçinin öz sətirlərini
                // qaytarır (başqasının tapşırığını göstərmək məlumat sızmasıdır).
                services.AddSingleton<KompasOS.Core.Interfaces.ITaskRepository,
                    KompasOS.Infrastructure.Database.SupabaseTaskRepository>();
                // «Xal Balansım» kartı — `GetCardSummaryAsync` TƏK aqreqat sorğudur
                // (ledger cəmi + bloklanmış mükafat xalları + kataloq), N+1 yoxdur.
                services.AddSingleton<KompasOS.Core.Interfaces.IPointsEntryRepository,
                    KompasOS.Infrastructure.Database.SupabasePointsEntryRepository>();
                // «Növbə təhvili qeydləri» kartı. Görünmə pəncərəsi SQL-də DEYİL, oxu anında
                // tətbiq olunur — Root həddi dəyişəndə köhnə qeydlər dərhal ona tabe olsun.
                services.AddSingleton<KompasOS.Core.Interfaces.IShiftHandoffNoteRepository,
                    KompasOS.Infrastructure.Database.SupabaseShiftHandoffNoteRepository>();
                // K-17 qalığı: qeydlərin YAZILMASI və qəbulu. Görünmə pəncərəsi + «öz qeydim
                // deyil» süzgəci də buradadır — əvvəl `EmployeeHomeDataLoader`-də idi, yəni
                // yazma yolu gələndə eyni qayda iki yerdə yaşayacaqdı.
                services.AddSingleton<KompasOS.Core.UseCases.ShiftHandoffUseCase>();

                // Qeyd: IDomainEventDispatcher burada YOX, aşağıda bir dəfə register olunur
                // (InProcessDomainEventDispatcher). Əvvəl burada LoggingDomainEventDispatcher
                // də vardı — DI "sonuncu qalib" davranışına söykənən gizli dublikat idi.

                // ─────────────────────────────────────────────────────────────────
                // Wave 1 + Wave 2a — autonomous parity port (24 UC + ~30 interface)
                // Bu bloklar ARTIQ Supabase impl-lərinə keçirilib (əvvəl in-memory idi və
                // proqram bağlananda bütün data itirdi). InMemory* siniflər SİLİNMİR —
                // testlərdə fake kimi işlədilir.
                // ─────────────────────────────────────────────────────────────────

                // HR/Users cluster (7 UC + 4 interface)
                // SWAP: vəzifə/ştat cədvəli tenant konfiqurasiyasıdır — davamlı olmalıdır.
                services.AddSingleton<KompasOS.Core.Interfaces.IPositionRepository, KompasOS.Infrastructure.Database.SupabasePositionRepository>();
                // SWAP: işçi sənədləri (müqavilə, tibbi arayış) — RAM-da saxlanması compliance pozuntusu idi.
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeDocumentRepository, KompasOS.Infrastructure.Database.SupabaseEmployeeDocumentRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IStaffingPatternRepository, KompasOS.Infrastructure.Database.SupabaseStaffingPatternRepository>();
                // SWAP: ştat tarixçəsi yalnız DB-dən mənalıdır — RAM impl həmişə boş qaytarırdı.
                services.AddSingleton<KompasOS.Core.Interfaces.IStaffingHistoryProvider, KompasOS.Infrastructure.Database.SupabaseStaffingHistoryProvider>();
                // EHTİYAT NÜSXƏ (2026-09-27): köhnə «əməliyyatlar» faylsız `pending://` sətri yazırdı.
                // İndi TenantBackupService həqiqi şifrəli fayl yazır, yoxlayır və sonra qeyd edir;
                // eyni nüsxə hər iki port (əməliyyat + quraşdırma) və gecə işçisi üçündür.
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupCatalog, KompasOS.Infrastructure.Database.SupabaseBackupCatalog>();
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
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupOperations>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Backup.TenantBackupService>());
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupSetup>(
                    sp => sp.GetRequiredService<KompasOS.Infrastructure.Backup.TenantBackupService>());
                // Gecə nüsxəsi — qovluğa çıxışı olan ilk açıq kompüter götürür (bax sinif şərhi).
                services.AddHostedService<KompasOS.Infrastructure.Backup.BackupSchedulerWorker>();
                // Toplu maaş dəyişikliyi portu — REAL Postgres adapteri
                // (`kompasos.employee_compensation`, `015-employee-compensation.sql`).
                //
                // Əvvəl burada `UnavailableEmployeeCompensationStore` fail-loud stub-ı
                // qeydiyyatdan keçirdi, çünki canlı sxemdə maaş cədvəli YOX idi. Nəticədə
                // «Toplu Əməliyyatlar → İcra et» həmişə «Əməliyyat alınmadı» verirdi.
                // Miqrasiya gəldi, stub isə öz rolunu saxlayır: cədvəl hələ tətbiq
                // olunmayıbsa adapter 42P01-i tutub EYNİ aydın mətnlə rədd edir.
                services.AddSingleton<KompasOS.Core.Application.Employees.IEmployeeCompensationStore,
                    KompasOS.Infrastructure.Database.SupabaseEmployeeCompensationStore>();
                services.AddSingleton<KompasOS.Core.Application.Employees.BulkOperationsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.UserManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.EmployeeProfileUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.EmployeeDocumentsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PositionManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DocumentComplianceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.StaffingPatternUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.BackupAccessUseCase>();

                // Integration/Config cluster (7 UC + 13 interface + SecretCipher + 3 Erp testers)
                // DÜZƏLİŞ: əvvəl `AddSingleton<SecretCipher>()` idi, lakin sinifin YEGANƏ
                // konstruktoru `string keyFilePath` alır — konteyner `string`-i həll edə bilmir və
                // ilk resolve-da `InvalidOperationException` atılırdı. Qüsur gizli qalmışdı, çünki
                // SecretCipher yalnız lazy şəkildə (Telegram repo-su açılanda) istənilirdi.
                // `Default()` DPAPI ilə qorunan `%PROGRAMDATA%\KompasOS\kompasos.secret.key`-i qurur.
                services.AddSingleton(_ => KompasOS.Infrastructure.Security.SecretCipher.Default());
                // SWAP: Telegram bot token-i şifrələnmiş şəkildə DB-də qalmalıdır (SecretCipher ilə).
                // Telegram konfiqurasiyası İKİ port verir: domenə MASKALI
                // (`ITelegramConfigRepository`), şlüzə isə DEŞİFRƏ olunmuş token
                // (`ITelegramCredentialsSource`). Hər ikisi EYNİ nüsxədən gəlməlidir —
                // ayrı-ayrı qeydiyyat iki Npgsql data source və iki keş demək olardı
                // (Y-15 sayğacını da artırardı).
                services.AddSingleton<KompasOS.Infrastructure.Database.SupabaseTelegramConfigRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITelegramConfigRepository>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseTelegramConfigRepository>());
                services.AddSingleton<KompasOS.Infrastructure.Integrations.ITelegramCredentialsSource>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseTelegramConfigRepository>());
                // SWAP: quraşdırılmış plugin siyahısı — restart-dan sonra da qalmalıdır.
                services.AddSingleton<KompasOS.Core.Interfaces.IPluginRegistry, KompasOS.Infrastructure.Database.SupabasePluginRegistry>();
                // TƏHLÜKƏSİZLİK DÜZƏLİŞİ (backend audit): əvvəl burada
                // `InMemoryPluginSignatureVerifier` qeydiyyatlı idi və o, paket faylı MÖVCUD
                // olduğu halda HƏMİŞƏ `Verified=true` qaytarır (öz sənədi «test/dev üçündür»
                // deyir). Plugin isə — sihirbazın öz banneri ilə — «sistemin ROOT icazələri
                // ilə işləyəcək». Yəni imzasız, istənilən paket istehsalatda qəbul olunurdu.
                //
                // İndi açar varsa REAL HMAC yoxlayıcısı, yoxdursa HƏR paketi RƏDD edən
                // fail-closed yoxlayıcı qoşulur. Sükutla «doğrulandı» demək variantı
                // TAMAMİLƏ çıxarılıb: imza yoxlaması ya işləyir, ya da qapı bağlıdır.
                services.AddSingleton<KompasOS.Core.Interfaces.IPluginSignatureVerifier>(sp =>
                {
                    var key = Environment.GetEnvironmentVariable(
                        KompasOS.Infrastructure.Database.PluginSignatureKey.EnvVar);
                    if (!string.IsNullOrWhiteSpace(key))
                        return new KompasOS.Infrastructure.Database.HmacPluginSignatureVerifier(key);

                    return new KompasOS.Infrastructure.Database.UnavailablePluginSignatureVerifier(
                        sp.GetRequiredService<ILogger<
                            KompasOS.Infrastructure.Database.UnavailablePluginSignatureVerifier>>());
                });
                // SWAP: `erp_servers` çoxserverli 1C konnektorunun MƏNBƏYİDİR — RAM-da olması
                // hər açılışda bütün ERP server konfiqurasiyalarının itməsi demək idi.
                services.AddSingleton<KompasOS.Core.Interfaces.IErpServerRepository, KompasOS.Infrastructure.Database.SupabaseErpServerRepository>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.HttpOneCConnectionTester>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.ComOneCConnectionTester>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.FileExchangeConnectionTester>();
                services.AddSingleton<KompasOS.Core.Interfaces.IErpConnectionTester, KompasOS.Infrastructure.Integrations.OneC.ErpConnectionTester>();
                // SWAP: webhook endpoint-ləri + şifrələnmiş secret — konfiqurasiya datasıdır.
                services.AddSingleton<KompasOS.Core.Interfaces.IWebhookRepository, KompasOS.Infrastructure.Database.SupabaseWebhookRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantBrandingRepository, KompasOS.Infrastructure.Database.SupabaseTenantBrandingRepository>();
                // SWAP: ilk quraşdırma sihirbazı — RAM-a yazsa, sihirbaz bitəndə tenant BOŞ qalırdı.
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunEmployeeWriter, KompasOS.Infrastructure.Database.SupabaseFirstRunEmployeeWriter>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunStoreWriter, KompasOS.Infrastructure.Database.SupabaseFirstRunStoreWriter>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunPositionLookup, KompasOS.Infrastructure.Database.SupabaseFirstRunPositionLookup>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantProvisioning, KompasOS.Infrastructure.Database.SupabaseTenantProvisioning>();
                // SWAP: DB switcher (Cloud ↔ Private) — endpoint, read-only rejim, offline bufer
                // boşaltma və `db_migration_events` audit izi HAMISI real DB-də olmalıdır; RAM impl
                // keçidin pre-flight yoxlamalarını mənasız edirdi (bax CLAUDE.md DB switcher tələbi).
                services.AddSingleton<KompasOS.Core.Interfaces.IDbEndpointRepository, KompasOS.Infrastructure.Database.SupabaseDbEndpointRepository>();
                // DÜRÜST UĞURSUZLUQ > SAXTA ROLLBACK. Əvvəl burada `InMemoryDatabaseMigrator`
                // qeydiyyatdaydı və o, seed-i endpoint METADATA-sından qurur
                // (`$"{Kind}:{Id:N}:{DisplayName}"`), `CopyAsync`/`SwitchActiveAsync` isə
                // no-op-dur. `DbSwitchUseCase` preflight-i MƏNBƏ, postflight-i HƏDƏF üzərində
                // hesablayıb bərabərlik tələb etdiyi, `MigrationPlan.Create` isə eyni ID-ni
                // qadağan etdiyi üçün iki seed HƏMİŞƏ fərqli çıxırdı → hər keçid
                // «barmaq izləri fərqlənir — məlumat tam köçürülməyib» ilə rollback olurdu.
                // Yəni satış xüsusiyyəti kimi göstərilən «Cloud ↔ Özəl Server keçidi»
                // HƏR DƏFƏ uğursuz idi, özü də səbəbi yanlış göstərməklə.
                //
                // `NpgsqlDatabaseMigrator` real checksum hesablayır və köçürməni
                // dəstəkləmədiyini AÇIQ `NotSupportedException` ilə bildirir — operator
                // «keçid mümkün deyil» görür, «məlumat itdi» yox.
                services.AddSingleton<KompasOS.Core.Interfaces.IDatabaseMigrator, KompasOS.Infrastructure.Database.NpgsqlDatabaseMigrator>();
                services.AddSingleton<KompasOS.Core.Interfaces.IReadOnlyModeController, KompasOS.Infrastructure.Database.SupabaseReadOnlyModeController>();
                services.AddSingleton<KompasOS.Core.Interfaces.IOfflineBufferDrain, KompasOS.Infrastructure.Database.SupabaseOfflineBufferDrain>();
                services.AddSingleton<KompasOS.Core.Interfaces.IMigrationEventLog, KompasOS.Infrastructure.Database.SupabaseMigrationEventLog>();
                // Qeyd: port-int UC-ləri Application/{Feature}/ alt-namespace-lərində
                services.AddSingleton<KompasOS.Core.Application.Notifications.TelegramConfigUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Plugins.PluginManagementUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Erp.ErpConnectionUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Webhooks.WebhookRegistryUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Branding.TenantBrandingUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Onboarding.FirstRunSetupUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Infrastructure.DbSwitchUseCase>();

                // POS/Ops/Analytics cluster (10 UC + 15 interface + 3 log-notifiers)
                // Qeyd: bu interface-lər UseCase faylının yanındadır (CLAUDE.md-nin
                // "UseCase-lə bağlı struktur qaytarırsa use-case faylının yanında" qaydası)
                // → namespace `KompasOS.Core.UseCases`, `Interfaces` DEYİL.
                // SWAP: kataloq/kampaniya/POS həddi — hamısı tenant konfiqurasiya datasıdır.
                services.AddSingleton<KompasOS.Core.UseCases.ICatalogRepository, KompasOS.Infrastructure.Database.SupabaseCatalogRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.ICampaignPeriodRepository, KompasOS.Infrastructure.Database.SupabaseCampaignPeriodRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IPosThresholdRepository, KompasOS.Infrastructure.Database.SupabasePosThresholdRepository>();
                // SWAP: rol axtarışı — RAM impl həqiqi işçi rollarını görmürdü (səhv icazə qərarı riski).
                services.AddSingleton<KompasOS.Core.UseCases.IPosThresholdRoleLookup, KompasOS.Infrastructure.Database.SupabasePosThresholdRoleLookup>();
                // SWAP: satış baxış növbəsi — təsdiq/rədd qərarları audit izi tələb edir.
                services.AddSingleton<KompasOS.Core.UseCases.ISalesReviewQueueRepository, KompasOS.Infrastructure.Database.SupabaseSalesReviewQueueRepository>();
                // SWAP: xal köçürməsi `points_ledger`-ə yazılır (köhnə sətir REVERSED + yeni sətir,
                // bir tranzaksiyada). RAM impl yalnız növbəyə yığırdı — yəni yenidən-təyinat
                // işçinin balansına HEÇ VAXT təsir etmirdi.
                services.AddSingleton<KompasOS.Core.UseCases.ISalesPointsAdjuster, KompasOS.Infrastructure.Database.SupabaseSalesPointsAdjuster>();
                // SWAP: sinxronizasiya konfliktləri — CONFLICT sətirləri HR_Admin əl ilə həll edənə
                // qədər saxlanmalıdır; RAM-da olması konfliktin sükutla itməsi demək idi (CLAUDE.md).
                services.AddSingleton<KompasOS.Core.UseCases.ISyncConflictRepository, KompasOS.Infrastructure.Database.SupabaseSyncConflictRepository>();
                // SWAP: cərimə batch sorğuları — cərimə datası ilə eyni mənbədən oxunmalıdır.
                services.AddSingleton<KompasOS.Core.UseCases.IFineBatchQueries, KompasOS.Infrastructure.Database.SupabaseFineBatchQueries>();
                // SWAP: əlavə iş saatları — əmək haqqı hesablamasının girişidir, itməməlidir.
                services.AddSingleton<KompasOS.Core.UseCases.IOvertimeLogRepository, KompasOS.Infrastructure.Database.SupabaseOvertimeLogRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IWorkedHoursProvider, KompasOS.Infrastructure.Database.SupabaseWorkedHoursProvider>();
                // Y-38 — bildirişlər artıq GÖNDƏRİLİR. Log impl-i DEKORATORUN İÇİNDƏ qalır:
                // «notifikasiya audit-siz qeyd edilməz» (SPEC bölmə 8) — Telegram söndürülmüş
                // tenant-da hadisə yenə jurnalda görünür. Əvəzləsəydik, o, heç yerdə qalmazdı.
                services.AddSingleton<KompasOS.Infrastructure.Notifications.LogOvertimeNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IOvertimeNotifier>(sp =>
                    new KompasOS.Infrastructure.Notifications.TelegramOvertimeNotifier(
                        sp.GetRequiredService<KompasOS.Infrastructure.Notifications.LogOvertimeNotifier>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.ITelegramSupportBot>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Notifications.TelegramOvertimeNotifier>>()));
                // SWAP: göndərilmiş xatırlatma jurnalı — RAM-da olması restart-dan sonra EYNİ
                // xatırlatmanın təkrar göndərilməsi demək idi (idempotentlik pozulurdu).
                services.AddSingleton<KompasOS.Core.UseCases.ISentReminderLog, KompasOS.Infrastructure.Database.SupabaseSentReminderLog>();
                services.AddSingleton<KompasOS.Infrastructure.Notifications.LogReminderSender>();
                // #30/#31 — GÖNDƏRİCİ ZƏNCİRİ: jurnal (audit izi) → Telegram (sahibkarın
                // kanalı) → SMTP (MÜŞTƏRİNİN əlaqə ünvanı). Sıra qəsdəndir: SMTP sınsa belə
                // hadisə artıq jurnalda və Telegram-dadır. Əvvəl zəncir Telegram-da bitirdi,
                // yəni `ReminderMessage.ContactEmail` daşınır, LAKİN heç vaxt işlədilmirdi —
                // müştəri heç bir xatırlatma almırdı.
                services.AddSingleton<KompasOS.Core.UseCases.IReminderSender>(sp =>
                    new KompasOS.Infrastructure.Notifications.SmtpReminderSender(
                        new KompasOS.Infrastructure.Notifications.TelegramReminderSender(
                            sp.GetRequiredService<KompasOS.Infrastructure.Notifications.LogReminderSender>(),
                            sp.GetRequiredService<KompasOS.Core.Interfaces.ITelegramSupportBot>(),
                            sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                            sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Notifications.TelegramReminderSender>>()),
                        sp.GetRequiredService<KompasOS.Infrastructure.Notifications.ISmtpCredentialsSource>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IAmbientTenantContext>(),
                        sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Notifications.SmtpReminderSender>>()));
                // SWAP: digest abunəlikləri + metrikləri — metriklər yalnız real DB-dən mənalıdır.
                services.AddSingleton<KompasOS.Core.UseCases.IExecutiveDigestRepository, KompasOS.Infrastructure.Database.SupabaseExecutiveDigestRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IDigestMetricProvider, KompasOS.Infrastructure.Database.SupabaseDigestMetricProvider>();
                services.AddSingleton<KompasOS.Infrastructure.Notifications.LogDigestNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IDigestNotifier>(sp =>
                    new KompasOS.Infrastructure.Notifications.TelegramDigestNotifier(
                        sp.GetRequiredService<KompasOS.Infrastructure.Notifications.LogDigestNotifier>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.ITelegramSupportBot>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Notifications.TelegramDigestNotifier>>()));
                // SWAP: mağazalararası benchmark — RAM impl uydurma rəqəm qaytarırdı.
                services.AddSingleton<KompasOS.Core.UseCases.IBenchmarkMetricProvider, KompasOS.Infrastructure.Database.SupabaseBenchmarkMetricProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.CatalogManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.CampaignPeriodsUseCase>();
                // KPI xalları və hədiyyələr (sahibin qərarı 2026-09-28): aylıq 1C satışı → təsdiq →
                // xal; xal → hədiyyə sorğusu → icraçı. Kim təsdiqləyir/icra edir — flag-lərlə, dərəcə
                // SALES_POINTS_CURRENCY_PER_POINT Root parametri ilə.
                services.AddSingleton<KompasOS.Core.Interfaces.IRewardCatalogRepository,
                    KompasOS.Infrastructure.Database.SupabaseRewardCatalogRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IRewardRedemptionRepository,
                    KompasOS.Infrastructure.Database.SupabaseRewardRedemptionRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IMonthlySalesPointsSource,
                    KompasOS.Infrastructure.Database.SupabaseMonthlySalesPointsSource>();
                services.AddSingleton<KompasOS.Core.UseCases.RewardCatalogUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.RewardRedemptionUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.MonthlySalesPointsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PosThresholdUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.SalesReviewQueueUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.SyncConflictsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.OvertimeTrackingUseCase>();
                // QEYDİYYATSIZ İDİ (backend audit): `EmployeeSelfServiceActions` konstruktorda
                // `OpenShiftMarketUseCase` tələb edir; qeydiyyat olmadığı üçün MS.DI onu HƏLL EDƏ
                // BİLMİRDİ və `GetService<IEmployeeSelfServiceActions>()` null QAYTARMIR —
                // `InvalidOperationException` ATIR. İstisna `KioskShellViewModel`-də ana ekranın
                // yüklənməsindən ƏVVƏL baş verirdi, ona görə satıcının kiosk ekranındakı BÜTÜN
                // kartlar boş qalırdı. Eyni sinif səhv əvvəl `EmployeeTransferUseCase` və
                // `TaskWorkflowUseCase` üçün də olub — bu, üçüncü halıdır.
                services.AddSingleton<KompasOS.Core.Application.OpenShifts.OpenShiftMarketUseCase>();

                services.AddSingleton<KompasOS.Core.UseCases.PaymentRemindersUseCase>();

                // #30 — xatırlatma zəncirinin İLK halqası. Bu mənbə yox idi, ona görə
                // `PaymentRemindersUseCase`-i çağıran heç nə yazıla bilmirdi (CLAUDE.md §10).
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantBillingSource,
                                      KompasOS.Infrastructure.Database.SupabaseTenantBillingSource>();

                // #31 — SMTP anbarı BİR nüsxədir və İKİ portu daşıyır: ekran (parolsuz) və
                // göndərici (parolu deşifrə edən). İki ayrı nüsxə `_tableExists` keşini
                // ikiləşdirər və eyni sual iki dəfə DB-yə gedərdi.
                services.AddSingleton<KompasOS.Infrastructure.Database.SupabaseSmtpConfigRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.ISmtpSettingsSource>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseSmtpConfigRepository>());
                services.AddSingleton<KompasOS.Infrastructure.Notifications.ISmtpCredentialsSource>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Database.SupabaseSmtpConfigRepository>());
                services.AddSingleton<KompasOS.Core.Interfaces.ISmtpTestSender,
                                      KompasOS.Infrastructure.Notifications.SmtpTestSender>();

                services.AddSingleton<KompasOS.UI.ViewModels.Payments.PaymentsViewModel>();
                services.AddTransient<KompasOS.UI.Views.Payments.PaymentsView>();

                // #30 — GÜNDƏLİK PLANLAYICI. Əvvəl QƏSDƏN yazılmamışdı, çünki müştəri
                // siyahısının mənbəyi yox idi; mənbə yazıldıqdan sonra o səbəb qalxdı.
                services.AddHostedService<KompasOS.Infrastructure.Notifications.PaymentReminderWorker>();
                services.AddSingleton<KompasOS.Core.UseCases.ExecutiveDigestUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.MultiStoreBenchmarkUseCase>();

                // Use-case-lər
                services.AddSingleton<KompasOS.Core.UseCases.MorningCheckInUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AttendanceApprovalUseCase>();
                // #26 QƏRARI TAMAMLANDI (backend audit): üçlükdən yalnız
                // `PermissionRequestUseCase` çıxarılmışdı, bu ikisi qalmışdı — halbuki hər
                // ikisi `IPermissionFlowStore` tələb edir və həmin portun `src/` altında
                // HEÇ BİR implementasiyası yoxdur. Qeydiyyat lazy olduğu üçün açılış sınmırdı,
                // lakin onları KİMSƏ istəyən kimi `Unable to resolve service` atılacaqdı —
                // yəni gizli mina. Axın `LeaveVerificationUseCase` ilə əvəzlənib.
                // Siniflər SİLİNMİR: `StoreScope` reqressiya testləri onlara söykənir.
                // #26 — `ShiftUseCase` QEYDİYYATDAN ÇIXARILDI: anbarı yalnız yaddaşdadır və
                // axın `MorningCheckInUseCase` + attendance_records ilə əvəzlənib. Bax sinif başlığı.
                // `FineCalculationUseCase` SİLİNDİ — bax yuxarıdakı izah (ölü model).
                services.AddSingleton<KompasOS.Core.UseCases.FineIssuanceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineReviewUseCase>();
                // K-18 — cərimə etirazı axını. Repozitoriya canlı `kompasos.fine_appeals`
                // cədvəlinə yazır (yeni DDL YOXDUR); use case həm işçinin göndərmə yolunu,
                // həm HR-ın qərar yolunu təmin edir və icazə qapıları ORADADIR.
                services.AddSingleton<KompasOS.Core.Interfaces.IFineAppealRepository,
                    KompasOS.Infrastructure.Database.SupabaseFineAppealRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.FineAppealUseCase>();
                // #26 — `AttendanceReportUseCase` QEYDİYYATDAN ÇIXARILDI: aylıq davamiyyət
                // ixracı `MonthlyReportsViewModel`-dədir və ondan zəngindir (dövr seçimi,
                // çoxlu mağaza, ixrac qeydləri, sabit sütun müqaviləsi). İkinci düymə eyni
                // ekranda iki «rəsmi» fayl yaradardı — bax sinifin başlığı.
                services.AddSingleton<KompasOS.Core.UseCases.DeviceRegistrationUseCase>();
                // #43 — bu maşını cihaz reyestrinə PENDING kimi yazır. Əvvəl
                // `RegisterAsync`-in bütün `src/` ağacında SIFIR çağırışı vardı, yəni
                // `registered_devices` heç vaxt dolmurdu və «Cihaz İdarəetməsi» ekranı
                // həmişə boş görünürdü. Təsdiq AVTOMATİK DEYİL — admin ekrandan verir.
                services.AddHostedService<KompasOS.Infrastructure.Persistence.DeviceSelfRegistrationWorker>();
                services.AddSingleton<KompasOS.Core.UseCases.FraudDetectionUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.CanaryRolloutUseCase>();

                // CSHARP-5: Payslip PDF
                // #61 — ƏVVƏL burada `InMemoryPayslipDataStore` vardı və o, UYDURMA maaş
                // qaytarırdı («Test İşçi», 800 baza, 120 bonus). Payslip ekranı yazılan gün
                // hər işçi öz OLMAYAN maaşını PDF kimi alacaqdı. Maaş cədvəli sxemdə yoxdur
                // (bax UnavailableEmployeeCompensationStore araşdırması), ona görə port
                // AÇIQ imtina edir — yalan rəqəmdən boş ekran yaxşıdır.
                services.AddSingleton<KompasOS.Core.UseCases.IPayslipDataStore, KompasOS.Infrastructure.Database.UnavailablePayslipDataStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IPayslipRenderer, KompasOS.Infrastructure.Database.QuestPdfPayslipRenderer>();
                services.AddSingleton<KompasOS.Core.UseCases.PayslipUseCase>();

                // Domain event dispatcher (in-process)
                services.AddSingleton<KompasOS.Core.Interfaces.IDomainEventDispatcher, KompasOS.Infrastructure.Database.InProcessDomainEventDispatcher>();

                // «Bildirişlər» — hadisə emalçıları (2026-09-26). Əvvəl HEÇ BİR emalçı qeydiyyatda
                // deyildi: elan, tapşırıq, qərar və cərimə hadisələri `DOMAIN_EVENT_NO_HANDLER`
                // kimi itirdi, zəng boş qalırdı. Bir sinif bir neçə hadisəni tutur — hər interfeys
                // eyni tək nüsxəyə yönəldilir (dispatcher `IEnumerable<IDomainEventHandler<T>>` soruşur).
                services.AddSingleton<KompasOS.Core.Interfaces.INotificationWriter,
                    KompasOS.Infrastructure.Database.SupabaseNotificationWriter>();
                services.AddSingleton<KompasOS.Infrastructure.Notifications.DomainEventNotifications>();
                AddNotificationHandler<KompasOS.Core.Domain.Announcements.AnnouncementBroadcastEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Tasks.TaskAssignedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Rewards.RewardRequestedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Rewards.RewardRedemptionDecidedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.SalesPoints.MonthlySalesPointsAwardedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Tasks.TaskEvidenceSubmittedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Tasks.TaskEvidenceReviewedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Tasks.TaskDeadlineEscalatedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.AnnualLeave.AnnualLeaveDecidedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Shifts.ShiftSwapDecidedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Employees.TransferDecidedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Fines.FinePublishedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Fines.FineReversedEvent>(services);
                // 2026-09-27 — «bütün bildirişlər işləməlidir»: sorğular təsdiqləyənə, qərarlar
                // işçiyə, bayram/yeniliklər hamıya. Siyahı `EveryNotificationEventIsRegisteredTests`
                // ilə emalçının interfeysləri ilə tutuşdurulur — biri unudulsa test sınır.
                AddNotificationHandler<KompasOS.Core.Domain.AnnualLeave.AnnualLeaveRequestedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.AnnualLeave.AnnualLeaveCancelledEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Shifts.ShiftSwapRequestedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Employees.TransferRequestedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Fines.FineAppealSubmittedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Fines.FineAppealDecidedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Leaves.LeaveVerificationTimeoutEscalatedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Leaves.ManualTimeOverrideEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Attendance.MorningCheckInRejectedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Attendance.UnauthorizedAbsenceDetectedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Exceptions.ExceptionRaisedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.BreakGlass.BreakGlassRequestedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.OpenShifts.OpenShiftPostedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.OpenShifts.OpenShiftClaimedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.Performance.PerformanceReviewRecordedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Domain.WhatsNew.WhatsNewPublishedEvent>(services);
                AddNotificationHandler<KompasOS.Core.Interfaces.HolidayAddedEvent>(services);
                // Ad günü və «sabah bayramdır» — domen hadisəsi yoxdur (təqvim günü gəlir), dövri işçi.
                services.AddHostedService<KompasOS.Infrastructure.Notifications.DailyOccasionNotificationWorker>();

                // CSHARP-6: Root Control (sistema_limits)
                services.AddSingleton<IRootControlService, KompasOS.Infrastructure.Database.SupabaseRootControlService>();
                // Root Control şirkət seçicisi: `system_limits` per-tenant olduğu üçün ekran
                // hansı şirkətə yazacağını istifadəçidən soruşur (bax IRootControlTenantDirectory).
                services.AddSingleton<KompasOS.Core.Interfaces.IRootControlTenantDirectory,
                                      KompasOS.Infrastructure.Database.SupabaseRootControlTenantDirectory>();

                // CSHARP-7: inteqrasiyalar
                // Y-37: tənzimlənməmiş `AddHttpClient()` HƏR klientə 100 saniyəlik defolt
                // taymaut verirdi və bu, heç bir yerdə görünmürdü. Nəticə: 10 asılı webhook
                // dispatch-i ~1000 saniyə bloklayır; 80 MB installer zəif kanalda HƏMİŞƏ
                // 100-cü saniyədə kəsilirdi, yəni avtomatik yeniləmə heç vaxt tamamlanmırdı.
                //
                // Buradakı dəyərlər SON TAVANdır. Faktiki per-sorğu həddi Infrastructure
                // tərəfdə `system_limits`-dən oxunur (TELEGRAM_/ERP_/DRIVE_/UPDATE_*),
                // yəni Root onları dəyişdirə bilir.
                services.AddHttpClient();
                // Adsız (defolt) klient — `HttpClient`-i birbaşa inject edən yerlər.
                services.AddHttpClient(Microsoft.Extensions.Options.Options.DefaultName,
                    c => c.Timeout = TimeSpan.FromSeconds(30));
                services.AddHttpClient("telegram", c => c.Timeout = TimeSpan.FromSeconds(60));
                services.AddHttpClient("webhook", c => c.Timeout = TimeSpan.FromSeconds(30));
                // Yeniləmə klientində taymaut YOXDUR: 80 MB fayl istənilən həddi aşa bilər.
                // `AutoUpdateService` `ResponseHeadersRead` + `UPDATE_DOWNLOAD_TIMEOUT_SECONDS`
                // ilə özü məhdudlaşdırır — burada sabit hədd qoysaq, o hədd yükləmənin
                // ORTASINDA kəsilməyə çevrilərdi.
                services.AddHttpClient("update", c => c.Timeout = System.Threading.Timeout.InfiniteTimeSpan);
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.HttpOneCConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.ComOneCConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.FileExchangeConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.OneCConnectorSelector>();

                // ── Y-44: 1C satış sinxronizasiyası (əvvəl ÜÇ konnektor da bir log yazıb
                //    `Task.CompletedTask` qaytarırdı — «1C sinxron başladı» yazılır, HEÇ NƏ
                //    baş vermirdi). İndi sənədlər gətirilir, uğunlaşdırılır və idempotent yazılır.
                services.AddSingleton<KompasOS.Core.Interfaces.ISalesTransactionRepository,
                    KompasOS.Infrastructure.Database.SupabaseSalesTransactionRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IOneCMatchDirectory,
                    KompasOS.Infrastructure.Database.SupabaseOneCMatchDirectory>();
                services.AddSingleton<KompasOS.Core.Interfaces.IErpSyncCursorStore,
                    KompasOS.Infrastructure.Database.SupabaseErpSyncCursorStore>();
                services.AddSingleton<KompasOS.Core.UseCases.OneCSalesSyncUseCase>();
                // Y-48: sinxronizasiyanı DÖVRİ işlədən proses — əvvəl `SyncSalesPointsAsync`-i
                // çağıran heç nə yox idi, yəni 1C konfiqurasiya edilsə belə satışlar gəlmirdi.
                services.AddHostedService<KompasOS.Infrastructure.Integrations.OneC.OneCSyncWorker>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITelegramSupportBot>(sp =>
                    new KompasOS.Infrastructure.Integrations.TelegramSupportBot(
                        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("telegram"),
                        sp.GetRequiredService<KompasOS.Infrastructure.Integrations.ITelegramCredentialsSource>(),
                        // Konfiqurasiya PER-TENANT-dır (`telegram_config.tenant_id`). Sessiyanın
                        // tenant-i olmadan göndərmə baş tutmur — mesaj səhv şirkətin chat-ına
                        // düşməməlidir.
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IAmbientTenantContext>(),
                        sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Integrations.TelegramSupportBot>>()));
                services.AddSingleton<KompasOS.Core.Interfaces.IWebhookRegistry>(sp =>
                    new KompasOS.Infrastructure.Integrations.WebhookRegistryService(
                        sp.GetRequiredService<IConfigManager>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IAuditLog>(),
                        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("webhook"),
                        // Faza 6: webhook oxusu tenant-scoped-dur — sessiyanın tenant-i olmadan
                        // endpoint siyahısı oxunmur (cross-tenant sızma qapısı bağlandı).
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IAmbientTenantContext>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Integrations.WebhookRegistryService>>()));

                // UI xidmətləri
                services.AddSingleton<INavigationService, NavigationService>();

                // Wave 11 — snackbar bildirişi. Queue tək instans olur ki, MainWindow-un
                // Snackbar-ı və NotificationService eyni növbəni bölüşsün.
                services.AddSingleton<MaterialDesignThemes.Wpf.SnackbarMessageQueue>(_ =>
                    new MaterialDesignThemes.Wpf.SnackbarMessageQueue(TimeSpan.FromSeconds(3)));
                services.AddSingleton<INotificationService, MaterialDesignSnackbarNotificationService>();

                // İşçi kataloqu (Login üçün)
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeDirectory, KompasOS.Infrastructure.Database.SupabaseEmployeeDirectory>();

                // Cari aktor (real admin-tier login qoşulanadək paylaşılan placeholder — bax ICurrentActorContext).
                services.AddSingleton<KompasOS.UI.Services.ICurrentActorContext, KompasOS.UI.Services.CurrentActorContext>();

                // ───────────────────────── Google Drive inteqrasiyası ─────────────────────────
                // Qeydiyyat `DriveServiceRegistration`-dadır ki, `DriveDependencyInjectionTests`
                // MƏHZ istehsalat konfiqurasiyasını yoxlaya bilsin (sətirlər burada qalsaydı,
                // test onların surətini yoxlayardı və ikisi sükutla ayrıla bilərdi).
                // Ön şərtlər yuxarıda qeydiyyatdadır: IConfigManager, SecretCipher, ICurrentActorContext.
                services.AddDriveIntegration();

                // ViewModels — Transient (hər view yeni ViewModel götürür)
                services.AddTransient<MainWindowViewModel>();
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<LoginViewModel>();
                // Miqrasiya icraçısı Root panelinə ötürülür (#32/#74): operator artıq
                // komanda sətrinə çıxmadan sxemi tətbiq edə bilir.
                services.AddSingleton(sp => new Infrastructure.Database.SqlMigrationRunner(
                    sp.GetRequiredService<IConfigManager>(),
                    sp.GetRequiredService<ILogger<Infrastructure.Database.SqlMigrationRunner>>()));
                // Tətbiq olunmamış miqrasiyalar — Root-un shell zolağı. Qovluq Root panelinin
                // düyməsi ilə EYNİDİR (`.exe`-nin yanındakı `migrations\`): zolaq bir qovluğa,
                // düymə başqasına baxsaydı «gözləyir» deyib heç nə tətbiq etməzdi.
                services.AddSingleton<KompasOS.UI.Services.ISchemaMigrationStatus>(sp =>
                    new KompasOS.UI.Services.SchemaMigrationStatus(
                        sp.GetRequiredService<Infrastructure.Database.SqlMigrationRunner>(),
                        System.IO.Path.Combine(AppContext.BaseDirectory, "migrations"),
                        sp.GetRequiredService<ILogger<KompasOS.UI.Services.SchemaMigrationStatus>>()));
                services.AddSingleton(sp => new RootControlViewModel(
                    sp.GetRequiredService<IRootControlService>(),
                    sp.GetRequiredService<KompasOS.Core.Interfaces.IRootControlTenantDirectory>(),
                    sp.GetRequiredService<KompasOS.UI.Services.ICurrentActorContext>(),
                    sp.GetRequiredService<ILogger<RootControlViewModel>>(),
                    sp.GetRequiredService<Infrastructure.Database.SqlMigrationRunner>(),
                    sp.GetRequiredService<KompasOS.UI.Services.ISchemaMigrationStatus>()));
                services.AddSingleton<AdminDashboardViewModel>();
                services.AddSingleton<RecoveryViewModel>();
                services.AddSingleton<AnalyticsViewModel>();
                services.AddSingleton<EmployeesListViewModel>();
                services.AddSingleton<FinesReviewViewModel>();

                // «Yeni işçi» modalı — port + launcher + forma ViewModel-i.
                // Forma ViewModel-i TRANSIENT: modal ikinci dəfə açılanda əvvəlki sahələr
                // (ad, seçilmiş vəzifə, köhnə xəta mətni) qalmamalıdır.
                services.AddSingleton<KompasOS.UI.Services.Employees.IEmployeeFormPort,
                    KompasOS.UI.Services.Employees.EmployeeFormPort>();
                services.AddSingleton<KompasOS.UI.Services.Employees.IEmployeeFormLauncher,
                    KompasOS.UI.Views.Employees.EmployeeEditWindowLauncher>();
                services.AddTransient<KompasOS.UI.ViewModels.Employees.EmployeeEditViewModel>();

                // Wave 2b — 15 yeni view + ViewModel (3 cluster: HR/Users, Integration/Config, POS/Ops/Analytics)
                services.AddSingleton<KompasOS.UI.ViewModels.Users.UserManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Positions.PositionManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Profile.EmployeeProfileViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Documents.EmployeeDocumentsViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Backup.BackupAccessViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Erp.ErpConnectionViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Telegram.TelegramConfigViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Webhooks.WebhookRegistryViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Plugins.PluginManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.DbSwitch.DbSwitchViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Catalog.CatalogManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.SalesReview.SalesReviewQueueViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.SyncConflicts.SyncConflictsViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Fines.FineManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Campaigns.CampaignPeriodsViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Rewards.RewardCatalogViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Rewards.RewardRequestsViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Rewards.MonthlySalesPointsViewModel>();
                // Y-62 — export manual düzəlişləri (ExportPreflightUseCase-in UI qarşılığı).
                services.AddSingleton<KompasOS.UI.ViewModels.Exports.ExportCorrectionsViewModel>();
                // Y-28: HR illik məzuniyyət təsdiq ekranı — `AnnualLeaveUseCase` tam yazılmışdı,
                // amma heç bir ekran onu çağırmırdı: işçinin kioskdan göndərdiyi sorğu bazada qalırdı.
                services.AddSingleton<KompasOS.UI.ViewModels.Leaves.AnnualLeaveApprovalsViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Leaves.HolidayCalendarViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.FaceControl.FaceEnrollmentViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Employees.CameraOperatorStoresViewModel>();
                // Y-31 — manual cərimə ekranı (IssueManualAsync-in produksiya çağıranı).
                services.AddSingleton<KompasOS.UI.ViewModels.Fines.ManualFineIssueViewModel>();
                // ⚠ `TaskWorkflowUseCase` QEYDİYYATI ÇATIŞMIRDI — və bu, tapşırıq
                // ekranlarından ƏVVƏLKİ boşluqdur: `EmployeeSelfServiceActions` (yuxarıda
                // singleton) onu konstruktorda tələb edir, yəni işçinin kiosk self-service
                // axını çağırılan anda konteyner `InvalidOperationException` atırdı.
                // Açılışda görünmürdü, çünki resolve TƏNBƏLdir — səhv yalnız o yol
                // işlədiləndə üzə çıxırdı.
                services.AddSingleton<KompasOS.Core.Application.Tasks.TaskWorkflowUseCase>();

                services.AddSingleton<KompasOS.UI.ViewModels.Tasks.TaskBoardViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Tasks.TaskReviewViewModel>();
                services.AddSingleton<KompasOS.UI.Views.Tasks.TaskBoardView>();
                services.AddSingleton<KompasOS.UI.Views.Tasks.TaskReviewView>();
                services.AddSingleton<KompasOS.UI.ViewModels.Announcements.AnnouncementsViewModel>();
                services.AddSingleton<KompasOS.UI.Views.Announcements.AnnouncementsView>();
                services.AddSingleton<KompasOS.UI.Views.Users.UserManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Positions.PositionManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Profile.EmployeeProfileView>();
                services.AddSingleton<KompasOS.UI.Views.Documents.EmployeeDocumentsView>();
                services.AddSingleton<KompasOS.UI.Views.Backup.BackupAccessView>();
                services.AddSingleton<KompasOS.UI.Views.Erp.ErpConnectionView>();
                services.AddSingleton<KompasOS.UI.Views.Telegram.TelegramConfigView>();
                services.AddSingleton<KompasOS.UI.Views.Webhooks.WebhookRegistryView>();
                services.AddSingleton<KompasOS.UI.Views.Plugins.PluginManagementView>();
                services.AddSingleton<KompasOS.UI.Views.DbSwitch.DbSwitchView>();
                services.AddSingleton<KompasOS.UI.Views.Catalog.CatalogManagementView>();
                services.AddSingleton<KompasOS.UI.Views.SalesReview.SalesReviewQueueView>();
                services.AddSingleton<KompasOS.UI.Views.SyncConflicts.SyncConflictsView>();
                services.AddSingleton<KompasOS.UI.Views.Fines.FineManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Campaigns.CampaignPeriodsView>();
                services.AddTransient<KompasOS.UI.Views.Rewards.RewardCatalogView>();
                services.AddTransient<KompasOS.UI.Views.Rewards.RewardRequestsView>();
                services.AddTransient<KompasOS.UI.Views.Rewards.MonthlySalesPointsView>();
                services.AddSingleton<KompasOS.UI.Views.Exports.ExportCorrectionsView>();
                services.AddSingleton<KompasOS.UI.Views.Leaves.AnnualLeaveApprovalsView>();
                services.AddSingleton<KompasOS.UI.Views.Leaves.HolidayCalendarView>();
                services.AddSingleton<KompasOS.UI.Views.FaceControl.FaceEnrollmentView>();
                services.AddSingleton<KompasOS.UI.Views.Employees.CameraOperatorStoresView>();
                services.AddSingleton<KompasOS.UI.Views.Fines.ManualFineIssueView>();

                // Wave 3 — 14 yeni UC + 6 yeni view
                services.AddSingleton<KompasOS.Core.UseCases.LaborComplianceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PerformanceReviewsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.BehaviorBaselineUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AttritionRiskUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PairCorrelationUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DashboardLayoutUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ReportingUseCase>();
                // ─────────────────────────────────────────────────────────────────────
                // #22 — GECƏ İŞLƏRİ HEÇ VAXT İŞLƏMİRDİ. İki qüsur birləşmişdi:
                //   (a) konstruktor `string instanceId` tələb edir, konteynerdə isə `string`
                //       qeydiyyatı yoxdur — resolve anında istisna atılırdı;
                //   (b) `RunDueAsync` heç yerdən çağırılmırdı və reyestr BOŞ idi.
                // İndi kimlik açıq verilir, işlər qeydiyyatdan keçir, `NightlyJobWorker`
                // isə onları vaxtında çağırır (lease ilə — iki maşın eyni işi iki dəfə
                // icra etmir).
                // ─────────────────────────────────────────────────────────────────────
                services.AddSingleton(sp =>
                {
                    var runner = new KompasOS.Core.UseCases.JobRunnerUseCase(
                        sp.GetRequiredService<KompasOS.Core.UseCases.IScheduledJobRepository>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IJobRunnerLimits>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IAuditLog>(),
                        KompasOS.Infrastructure.Persistence.NightlyJobWorker.BuildInstanceId());

                    // Gecə işləri: hər biri ARTIQ yazılmış, lakin heç vaxt çağırılmayan
                    // use-case-dir (#26). Ağır olanlar `Heavy` işarələnir ki, GUI axını
                    // onları təsadüfən icra etməsin.
                    runner.Register(new KompasOS.Core.Domain.Jobs.ScheduledJob(
                        "attrition_risk.recalculate",
                        async (ctx, ct) =>
                        {
                            var r = await sp.GetRequiredService<KompasOS.Core.UseCases.AttritionRiskUseCase>()
                                .RecalculateAllAsync(ctx.TenantId, ct).ConfigureAwait(false);
                            return $"updated={r.EmployeesUpdated} highRisk={r.HighRiskCount}";
                        },
                        KompasOS.Core.Domain.Jobs.JobCadence.Daily,
                        KompasOS.Core.Domain.Jobs.JobWeight.Heavy));

                    runner.Register(new KompasOS.Core.Domain.Jobs.ScheduledJob(
                        "fraud.pair_correlation",
                        async (ctx, ct) =>
                        {
                            var findings = await sp.GetRequiredService<KompasOS.Core.UseCases.PairCorrelationUseCase>()
                                .EvaluateAsync(ctx.TenantId, ct).ConfigureAwait(false);
                            return $"findings={findings.Count}";
                        },
                        KompasOS.Core.Domain.Jobs.JobCadence.Daily,
                        KompasOS.Core.Domain.Jobs.JobWeight.Heavy));

                    return runner;
                });
                services.AddHostedService<KompasOS.Infrastructure.Persistence.NightlyJobWorker>();
                // #77 — CURRENCY_CODE-u CurrencyDisplay-a tətbiq edir; oxu async, format
                // yolu isə sinxrondur, ona görə dəyər fonda bir dəfə yazılır.
                services.AddHostedService<KompasOS.Infrastructure.Persistence.CurrencyDisplayWorker>();
                services.AddSingleton<KompasOS.Core.UseCases.AuditQueryUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DeveloperConsoleUseCase>();
                // TEXNİKİ DƏSTƏK → TELEQRAM KÖRPÜSÜ.
                // Əvvəl `AddSingleton<SupportChatUseCase>()` idi: MS.DI defolt dəyəri olan
                // parametrləri DOLDURMUR, ona görə `telegram`/`limits`/`profiles` həmişə
                // `null` qalırdı. Yəni port qeydiyyatlı olsa belə körpü bağlanmazdı —
                // açıq fabrik bunu görünən edir.
                services.AddSingleton<KompasOS.Core.UseCases.IChatArchiveSource>(sp =>
                    new KompasOS.Infrastructure.Database.SupabaseChatArchiveSource(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IConfigManager>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Database.SupabaseChatArchiveSource>>()));
                services.AddSingleton<KompasOS.Core.UseCases.ChatArchiveUseCase>();

                services.AddSingleton<KompasOS.Core.UseCases.IBranchConversationSource>(sp =>
                    new KompasOS.Infrastructure.Database.SupabaseBranchConversationSource(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IConfigManager>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Database.SupabaseBranchConversationSource>>()));

                // İşçinin öz texniki dəstək yazışması — sağ-aşağı söhbət düyməsi (2026-09-27).
                services.AddSingleton<KompasOS.Core.UseCases.ITechnicalSupportThreadSource>(sp =>
                    new KompasOS.Infrastructure.Database.SupabaseTechnicalSupportThreadSource(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IConfigManager>()));

                services.AddSingleton<KompasOS.Core.UseCases.ISupportSenderProfileSource>(sp =>
                    new KompasOS.Infrastructure.Database.SupabaseSupportSenderProfileSource(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IConfigManager>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Database.SupabaseSupportSenderProfileSource>>()));

                services.AddSingleton<KompasOS.Core.UseCases.SupportChatUseCase>(sp =>
                    new KompasOS.Core.UseCases.SupportChatUseCase(
                        sp.GetRequiredService<KompasOS.Core.UseCases.ISupportTicketRepository>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.ISupportThrottleRepository>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IServerClock>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IPermissionService>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IAuditLog>(),
                        sp.GetRequiredService<KompasOS.Core.Interfaces.ITelegramSupportBot>(),
                        sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.ISupportSenderProfileSource>()));
                services.AddSingleton<KompasOS.Core.UseCases.FaceControlUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FaceEnrollmentUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FaceDuplicatesUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ExportPreflightUseCase>();

                services.AddSingleton<KompasOS.UI.ViewModels.Branding.TenantBrandingViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Onboarding.FirstRunSetupWizardViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Staffing.StaffingPatternViewModel>();
                // Növbə matrisi (blocker #8): use-case və REAL repozitoriya onsuz da
                // qeydiyyatdaydı, YALNIZ ekran yox idi.
                // #26 — işdən çıxma checklist-i: anbar + use-case + ekran (heç biri yox idi).
                services.AddSingleton<KompasOS.Core.Interfaces.IOffboardingChecklistRepository,
                                      KompasOS.Infrastructure.Database.SupabaseOffboardingChecklistRepository>();
                services.AddSingleton<KompasOS.Core.Application.Offboarding.OffboardingChecklistUseCase>();
                services.AddSingleton<KompasOS.UI.ViewModels.Offboarding.OffboardingViewModel>();
                services.AddTransient<KompasOS.UI.Views.Offboarding.OffboardingView>();

                // #26 — davranış və fırıldaq konsolu: üç use-case-i (cütlük korrelyasiyası,
                // davranış bazası, kollyuziya balı) ilk dəfə çağıran ekran.
                services.AddSingleton<KompasOS.UI.ViewModels.Analytics.FraudConsoleViewModel>();
                services.AddTransient<KompasOS.UI.Views.Analytics.FraudConsoleView>();

                // #61 — istisna qutusu ekranı (use-case DI-da vardı, ekranı yox idi).
                services.AddSingleton<KompasOS.UI.ViewModels.Exceptions.ExceptionInboxViewModel>();
                services.AddTransient<KompasOS.UI.Views.Exceptions.ExceptionInboxView>();

                // #61 — sessiya idarəsi: use-case + ekran (heç biri yox idi).
                services.AddSingleton<KompasOS.Core.UseCases.SessionManagementUseCase>();
                services.AddSingleton<KompasOS.UI.ViewModels.Security.SessionManagementViewModel>();
                services.AddTransient<KompasOS.UI.Views.Security.SessionManagementView>();

                // #61 — toplu əməliyyatlar ekranı (use-case DI-da vardı, ekranı yox idi).
                services.AddSingleton<KompasOS.UI.ViewModels.Employees.BulkOperationsViewModel>();
                services.AddTransient<KompasOS.UI.Views.Employees.BulkOperationsView>();

                // #61 — «Nə Yeni?»: anbar + use-case + ekran (heç biri yox idi).
                services.AddSingleton<KompasOS.Core.Application.WhatsNew.IWhatsNewRepository,
                                      KompasOS.Infrastructure.Database.SupabaseWhatsNewRepository>();
                services.AddSingleton<KompasOS.Core.Application.WhatsNew.WhatsNewUseCase>();
                services.AddSingleton<KompasOS.UI.ViewModels.WhatsNew.WhatsNewViewModel>();
                services.AddTransient<KompasOS.UI.Views.WhatsNew.WhatsNewView>();

                // #61 — sahə hesabatları: anbar + use-case + ekran (heç biri yox idi).
                services.AddSingleton<KompasOS.Core.Interfaces.IFieldReportRepository,
                                      KompasOS.Infrastructure.Database.SupabaseFieldReportRepository>();
                services.AddSingleton<KompasOS.Core.Application.FieldReports.FieldReportUseCase>();
                services.AddSingleton<KompasOS.UI.ViewModels.FieldReports.FieldReportViewModel>();
                services.AddTransient<KompasOS.UI.Views.FieldReports.FieldReportView>();

                // #61 — performans qiymətləndirmə ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Performance.PerformanceReviewViewModel>();
                services.AddTransient<KompasOS.UI.Views.Performance.PerformanceReviewView>();

                // #61 — işdən çıxma riski ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Analytics.AttritionRiskViewModel>();
                services.AddTransient<KompasOS.UI.Views.Analytics.AttritionRiskView>();

                // #61 — Break-Glass ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Security.BreakGlassViewModel>();
                services.AddTransient<KompasOS.UI.Views.Security.BreakGlassView>();

                // #61 — Break-Glass ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Security.BreakGlassViewModel>();
                services.AddTransient<KompasOS.UI.Views.Security.BreakGlassView>();

                // #29 — filial köçürmə təsdiq ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Employees.TransferApprovalViewModel>();
                services.AddTransient<KompasOS.UI.Views.Employees.TransferApprovalView>();

                // #23 — növbə dəyişmə təsdiq ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Shifts.ShiftSwapApprovalViewModel>();
                services.AddTransient<KompasOS.UI.Views.Shifts.ShiftSwapApprovalView>();

                // #43 — cihaz reyestri ekranı.
                services.AddSingleton<KompasOS.UI.ViewModels.Devices.DeviceManagementViewModel>();
                services.AddTransient<KompasOS.UI.Views.Devices.DeviceManagementView>();
                services.AddSingleton<KompasOS.UI.ViewModels.Shifts.ShiftMatrixViewModel>();
                services.AddTransient<KompasOS.UI.Views.Shifts.ShiftMatrixView>();
                services.AddSingleton<KompasOS.UI.ViewModels.Compliance.DocumentComplianceViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Overtime.OvertimeTrackingViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.PosThresholds.PosThresholdViewModel>();
                services.AddSingleton<KompasOS.UI.Views.Branding.TenantBrandingView>();
                services.AddSingleton<KompasOS.UI.Views.Onboarding.FirstRunSetupWizard>();
                services.AddSingleton<KompasOS.UI.Views.Staffing.StaffingPatternView>();
                services.AddSingleton<KompasOS.UI.Views.Compliance.DocumentComplianceView>();
                services.AddSingleton<KompasOS.UI.Views.Overtime.OvertimeTrackingView>();
                services.AddSingleton<KompasOS.UI.Views.PosThresholds.PosThresholdView>();

                // Wave 4 — Wave 3 UC-ləri üçün real Postgres impl-lər (Supabase preferred)
                services.AddSingleton<KompasOS.Core.UseCases.IScheduledJobRepository, KompasOS.Infrastructure.Database.SupabaseScheduledJobRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IJobRunnerLimits, KompasOS.Infrastructure.Database.SystemLimitsJobRunnerLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IAuditLogReader, KompasOS.Infrastructure.Database.SupabaseAuditLogReader>();
                services.AddSingleton<KompasOS.Core.UseCases.ISupportTicketRepository, KompasOS.Infrastructure.Database.SupabaseSupportTicketRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.ISupportThrottleRepository, KompasOS.Infrastructure.Database.SupabaseSupportThrottleRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IReportingLimits, KompasOS.Infrastructure.Database.SystemLimitsReportingLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IPerformanceReviewRepository, KompasOS.Infrastructure.Database.SupabasePerformanceReviewRepository>();
                // ƏVVƏL `InMemoryKpiCatalogProvider` idi: kodda SABİT dörd KPI qaytarırdı,
                // halbuki həm aqreqatın, həm use-case-in şərhi «Root konfiqurasiyalıdır»
                // (PERFORMANCE_REVIEW_KPI_CATALOG) deyirdi. Müştəri öz göstəricilərini təyin
                // edə bilmirdi — paneldə dəyər yazılır, formada heç nə dəyişmirdi.
                services.AddSingleton<KompasOS.Core.UseCases.IKpiCatalogProvider, KompasOS.Infrastructure.Database.SystemLimitsKpiCatalogProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IPerformanceReviewNotifier, KompasOS.Infrastructure.Database.NoOpPerformanceReviewNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionSignalProvider, KompasOS.Infrastructure.Database.SupabaseAttritionSignalProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskScoreRepository, KompasOS.Infrastructure.Database.SupabaseAttritionRiskScoreRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskNotifier, KompasOS.Infrastructure.Database.NoOpAttritionRiskNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskLimits, KompasOS.Infrastructure.Database.SystemLimitsAttritionRiskLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.ICheckInHistoryReader, KompasOS.Infrastructure.Database.SupabaseCheckInHistoryReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorBaselineRepository, KompasOS.Infrastructure.Database.SupabaseBehaviorBaselineRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorBaselineLimits, KompasOS.Infrastructure.Database.SystemLimitsBehaviorBaselineLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IPairCheckInHistoryReader, KompasOS.Infrastructure.Database.SupabasePairCheckInHistoryReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IPairCorrelationLimits, KompasOS.Infrastructure.Database.SystemLimitsPairCorrelationLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.ILaborShiftReader, KompasOS.Infrastructure.Database.SupabaseLaborShiftReader>();
                services.AddSingleton<KompasOS.Core.UseCases.ILaborLimitsProvider, KompasOS.Infrastructure.Database.SystemLimitsLaborLimitsProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IFaceProfileReader, KompasOS.Infrastructure.Database.SupabaseFaceProfileReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IExportCorrectionRepository, KompasOS.Infrastructure.Database.SupabaseExportCorrectionRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardLayoutStore, KompasOS.Infrastructure.Database.SupabaseDashboardLayoutStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardCatalogProvider, KompasOS.Infrastructure.Database.InMemoryDashboardCatalogProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardLayoutLimits, KompasOS.Infrastructure.Database.SystemLimitsDashboardLayoutLimits>();

                // Wave 4 — auto-update mexanizmi
                // Y-42 — REAL manifest mənbəyi. Əvvəl `InMemoryUpdateManifestStore`
                // qeydiyyatdaydı və o, HƏMİŞƏ null qaytarırdı: avtomatik yeniləmə tam
                // yazılmış olsa da (imza, SHA-256, endirmə, quraşdırma) heç vaxt bir
                // yenilik görmürdü. `app_versions` cədvəli canlı sxemdə vardı və boş qalırdı.
                services.AddSingleton<KompasOS.Core.Interfaces.IUpdateManifestStore,
                    KompasOS.Infrastructure.Database.SupabaseUpdateManifestStore>();
                // Yeniləmə servisi ADLANDIRILMIŞ «update» klientini alır: adsız klientin
                // 30 saniyəlik həddi 80 MB installer üçün yararsızdır. Servis yükləməni
                // `ResponseHeadersRead` ilə axın kimi oxuyur və öz taymautunu tətbiq edir.
                services.AddSingleton<KompasOS.Core.Interfaces.IAutoUpdateService>(sp =>
                    new KompasOS.Infrastructure.Updates.AutoUpdateService(
                        sp.GetRequiredService<KompasOS.Core.Interfaces.IUpdateManifestStore>(),
                        sp.GetRequiredService<IRootControlService>(),
                        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("update"),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Updates.AutoUpdateService>>(),
                        // ⚠ `GetService` DEYİL, `GetRequiredService`. Konstruktor parametri
                        // opsionaldır (test və erkən-boot yolu servisi limitsiz qurur), lakin
                        // İSTEHSALAT qeydiyyatı onu MƏCBURİ tələb etməlidir: `ISystemLimits`
                        // qeydiyyatı bir gün silinsə və ya yeri dəyişsə, `GetService` sükutla
                        // `null` verər və `UPDATE_*` açarları yenidən ölü qalar — yəni indicə
                        // düzəltdiyimiz Y-41 səssizcə geri dönər. `GetRequiredService` isə
                        // həmin an, konteyner qurulanda partlayır.
                        sp.GetRequiredService<KompasOS.Core.Domain.Policies.ISystemLimits>()));

                // ─────────────────────────────────────────────────────────────────────
                // TETİKLƏYİCİ (blocker #5/#14). Yuxarıdakı servis TAM yazılmışdı — imza,
                // SHA-256, downgrade qorunması, staging, rollback — lakin bütün repoda onu
                // ÇAĞIRAN heç nə yox idi: nə worker, nə ViewModel, nə düymə. Yəni yeni
                // versiya müştəri maşınına HEÇ VAXT çatmırdı və hər buraxılışda hər mağazaya
                // əl ilə Setup.exe aparmaq lazım idi.
                //
                // Worker özü heç nə tətbiq etmir: `auto_update_enabled` söndürülü olduqda
                // (defolt) hər tur «disabled_by_root_toggle» səbəbi ilə dərhal qayıdır.
                // ─────────────────────────────────────────────────────────────────────
                services.AddHostedService<KompasOS.Infrastructure.Updates.AutoUpdateWorker>();

                // Wave 4 — qalan UI stub-lar (yalnız ui-remaining LocalAdapters — data agent yazmadı)
                // #24/#40/#41 — ƏVVƏL hər ikisi `InMemory*` idi və UYDURMA data qaytarırdı:
                // Dəstək Qutusu kodda seed edilmiş saxta biletləri, Developer Console isə sabit
                // yeddi «fp-a1 / NullReferenceException» sətrini göstərirdi. Real müştəri
                // müraciəti və real çökmə heç vaxt görünmürdü; cavab yazmaq da yalnız RAM-a
                // düşürdü. Hər iki cədvəl (`support_tickets`/`support_messages`, `crash_reports`)
                // canlı sxemdə VAR — yəni saxta datanın texniki səbəbi yox idi.
                services.AddSingleton<KompasOS.UI.LocalAdapters.ISupportInboxSource, KompasOS.UI.LocalAdapters.SupabaseSupportInboxSource>();
                services.AddSingleton<KompasOS.UI.LocalAdapters.ICrashSource, KompasOS.UI.LocalAdapters.SupabaseCrashSource>();

                // Wave 4 — 7 yeni ViewModel + View
                services.AddTransient<KompasOS.UI.ViewModels.Audit.AuditLogViewerViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Support.SupportInboxViewModel>();
                // Söhbət və zəng eyni oyunçunu paylaşır (fərqli Windows səs hadisələri ilə).
                services.AddSingleton<KompasOS.UI.Services.SystemChatSoundPlayer>();
                services.AddSingleton<KompasOS.UI.Services.IChatSoundPlayer>(
                    sp => sp.GetRequiredService<KompasOS.UI.Services.SystemChatSoundPlayer>());
                services.AddSingleton<KompasOS.UI.Services.INotificationSoundPlayer>(
                    sp => sp.GetRequiredService<KompasOS.UI.Services.SystemChatSoundPlayer>());
                services.AddTransient<KompasOS.UI.ViewModels.Support.InterBranchChatViewModel>();
                // Sağ-aşağı söhbət düyməsi: shell ilə yaşayan TƏK nüsxə; açılan hər tərəf isə
                // yeni ViewModel alır (pəncərə bağlananda view Unloaded → Dispose, poll dayanır).
                services.AddTransient<KompasOS.UI.ViewModels.Support.TechnicalSupportChatViewModel>();
                services.AddSingleton<Func<KompasOS.UI.ViewModels.Support.TechnicalSupportChatViewModel>>(sp =>
                    () => sp.GetRequiredService<KompasOS.UI.ViewModels.Support.TechnicalSupportChatViewModel>());
                services.AddSingleton<Func<KompasOS.UI.ViewModels.Support.InterBranchChatViewModel>>(sp =>
                    () => sp.GetRequiredService<KompasOS.UI.ViewModels.Support.InterBranchChatViewModel>());
                services.AddSingleton<KompasOS.UI.ViewModels.Support.ChatLauncherViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Support.ChatArchiveViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Developer.DeveloperConsoleViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Dashboard.DashboardBuilderViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Digest.ExecutiveDigestConfigViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Benchmarks.MultiStoreBenchmarkViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Plugins.PluginInstallWizardViewModel>();
                services.AddTransient<KompasOS.UI.Views.Audit.AuditLogViewerView>();
                services.AddTransient<KompasOS.UI.Views.Support.SupportInboxView>();
                services.AddTransient<KompasOS.UI.Views.Support.InterBranchChatView>();
                services.AddTransient<KompasOS.UI.Views.Support.ChatArchiveView>();
                services.AddTransient<KompasOS.UI.Views.Developer.DeveloperConsoleView>();
                services.AddTransient<KompasOS.UI.Views.Dashboard.DashboardBuilderView>();
                services.AddTransient<KompasOS.UI.Views.Digest.ExecutiveDigestConfigView>();
                services.AddTransient<KompasOS.UI.Views.Benchmarks.MultiStoreBenchmarkView>();
                services.AddTransient<KompasOS.UI.Views.Plugins.PluginInstallWizard>();

                // Aylıq Hesabatlar — ReportingUseCase-in istifadəçi qapısı (SPEC bölmə 6).
                // Transient: hər açılışda dövr/mağaza seçimi təmiz başlasın.
                services.AddTransient<KompasOS.UI.ViewModels.Reports.MonthlyReportsViewModel>();
                services.AddTransient<KompasOS.UI.Views.Reports.MonthlyReportsView>();

                // Bento demo — Faza 8 komponent kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.BentoDemoView>();

                // Liquid Glass demo — Faza 8 glass komponent kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.GlassDemoView>();

                // Haulix Shell demo — Faza 8 shell + status badges kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.HaulixDemoView>();

                // Wave 5 — Master License Panel (AYRI Window; yalnız IMasterSession.IsAuthenticated true olduqda açılır)
                services.AddSingleton<KompasOS.UI.Services.IMasterSession, KompasOS.UI.Services.InMemoryMasterSession>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.MasterLicensePanelHostViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.TenantSubscriptionListViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.VendorTelemetryDashboardViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.UpdateBroadcastViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.KillSwitchOrderWizardViewModel>();
                services.AddTransient<KompasOS.UI.Views.Master.TenantSubscriptionListView>();
                services.AddTransient<KompasOS.UI.Views.Master.VendorTelemetryDashboardView>();
                services.AddTransient<KompasOS.UI.Views.Master.UpdateBroadcastView>();
                services.AddTransient<KompasOS.UI.Views.Master.KillSwitchOrderWizardWindow>();
                services.AddTransient<KompasOS.UI.Views.Master.MasterLicensePanelHostWindow>();

                // Wave 6 — Help Center topic kataloqu (SPEC bölmə 7 tələbi)
                services.AddSingleton<KompasOS.UI.Services.IHelpTopicRegistry, KompasOS.UI.Services.HelpTopicRegistry>();

                // Wave 5 — Master License Panel UC + Vendor portları
                services.AddSingleton<KompasOS.Core.Application.Vendor.MasterLicensePanelUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Vendor.VendorTelemetryUseCase>();
                // #19 — telemetriyanı HAZIRLAYAN və GÖNDƏRƏN halqa. Use-case, anbar və vendor
                // paneli hazır idi, lakin `ReportAsync`-i çağıran HEÇ NƏ yox idi: panel həmişə
                // boş qalırdı. Sayğaclar dörd ayrı `count(...)` sorğusundan gəlir — PII yoxdur.
                services.AddSingleton<KompasOS.Core.UseCases.ITelemetryMetricsSource,
                                      KompasOS.Infrastructure.Vendor.SupabaseTelemetryMetricsSource>();
                services.AddHostedService<KompasOS.Infrastructure.Vendor.TelemetryReportWorker>();
                // ─────────────────────────────────────────────────────────────────────
                // VENDOR PORTLARI — REAL implementasiyalar.
                //
                // Əvvəl üçü də `InMemoryVendorStores.*`-a bağlı idi. Həmin sinfin ÖZ başlığı
                // bunu qadağan edir: «Niyə istehsalatda BU İSTİFADƏ EDİLMİR … Yalnız unit
                // test-lər üçün.» Nəticə: Master panel həmişə «0 tenant» göstərirdi,
                // kill-switch əmri RAM-da yaranıb proses bağlananda itirdi və müştəri
                // maşınına heç vaxt çatmırdı.
                //
                // TƏHLÜKƏSİZ KEÇİD: `VendorDataSource` DSN-i LAZY oxuyur (`GetAsync`),
                // yəni vendor DB konfiqurasiya olunmayıbsa DI konteynerinin qurulması
                // SINMIR — nasazlıq yalnız vendor ekranı açılanda, açıq mesajla üzə çıxır.
                // Bu, sükutla RAM stub-a düşməkdən yaxşıdır: orada nasazlıq HEÇ VAXT
                // görünmürdü.
                // ─────────────────────────────────────────────────────────────────────
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorSubscriptionRepository, KompasOS.Infrastructure.Vendor.SupabaseVendorSubscriptionRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorTelemetryRepository, KompasOS.Infrastructure.Vendor.SupabaseVendorTelemetryRepository>();
                // `IVendorLicenseClient` (mTLS, vendor API-yə ÇIXAN port) QƏSDƏN dəyişmir:
                // `MTlsVendorLicenseClient` KONSTRUKTORUNDA sertifikat/pin tələb edir və
                // onlarsız istisna atır — qeydiyyata salsaq vendor infrastrukturu qurulana
                // qədər tətbiq resolve anında çökərdi. Müştəri tərəfli lisenziya TƏTBİQİ
                // bu porta söykənmir: o, aşağıdakı `ILicenseTenantRepository` ilə tenant-ın
                // ÖZ bazasındakı `license_tenants` sətrindən oxunur.
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorLicenseClient, KompasOS.Infrastructure.Vendor.InMemoryVendorStores.InMemoryLicenseClient>();

                // ─────────────────────────────────────────────────────────────────────
                // LİSENZİYA TƏTBİQİ (müştəri tərəfi) — monetizasiya zənciri.
                //
                // `LicenseStatusUseCase` və `ILicenseTenantRepository` yazılmışdı, lakin
                // portun HEÇ BİR implementasiyası yox idi və use-case UI-dan heç vaxt
                // çağırılmırdı: lisenziya HEÇ YERDƏ yoxlanılmırdı. Müştəri abunəni
                // dayandırsa belə proqram işləməyə davam edirdi.
                // ─────────────────────────────────────────────────────────────────────
                services.AddSingleton<KompasOS.Core.Application.Licensing.ILicenseTenantRepository,
                    KompasOS.Infrastructure.Database.SupabaseLicenseTenantRepository>();
                services.AddSingleton<KompasOS.Core.Application.Licensing.LicenseStatusUseCase>();
                services.AddSingleton<KompasOS.UI.Services.ILicenseGate, KompasOS.UI.Services.LicenseGate>();
                services.AddSingleton<KompasOS.UI.ViewModels.Licensing.LicenseBlockedViewModel>();
                services.AddTransient<KompasOS.UI.Views.Licensing.LicenseBlockedView>();
                // «Mənim günüm» — kiosk məntiqinin adi proqramdakı qarşılığı.
                // «Yadda saxla» — yalnız istifadəçi adı, PAROL YOX (bax sinif şərhi).
                services.AddSingleton<KompasOS.UI.Services.RememberedUserStore>();
                services.AddTransient<KompasOS.UI.ViewModels.MyDay.MyDayViewModel>();
                services.AddTransient<KompasOS.UI.Views.MyDay.MyDayView>();
                services.AddHostedService<KompasOS.UI.Services.LicenseHeartbeatWorker>();
                // Y-63 — Master səlahiyyəti REAL vendor bazasından yoxlanılır.
                // Əvvəl `InMemoryMasterAuthGuard` qeydiyyatdaydı: onun whitelist-i heç vaxt
                // doldurulmurdu, yəni `IsMasterActorAsync` HƏMİŞƏ false qaytarırdı və panel
                // heç bir halda açıla bilmirdi (fail-closed idi, amma həm də funksiyasız).
                services.AddSingleton<KompasOS.Infrastructure.Vendor.VendorDataSource>();
                services.AddSingleton<KompasOS.Core.Interfaces.IMasterAuthGuard,
                    KompasOS.Infrastructure.Vendor.CertificateMasterAuthGuard>();

                // ─────────────────────────────────────────────────────────────────────
                // LİSENZİYA ZƏNCİRİNİN SON HALQASI — panel MÜŞTƏRİ bazasına yazır.
                //
                // Əvvəl Master paneli statusu yalnız VENDOR bazasında dəyişirdi. Müştəri
                // tətbiqi isə lisenziyanı ÖZ bazasından (`kompasos.license_tenants`)
                // oxuyur — yəni «bloklandı» yalnız panelin ekranında görünürdü, müştəri
                // işləməyə davam edirdi. İndi panel müştərinin bazasına qısa ömürlü
                // bağlantı açıb sətri yeniləyir; müştəri oflayndırsa sifariş növbədə
                // qalır və aşağıdakı işçi onu təkrar cəhd edir.
                //
                // Müştəri maşınında vendor DSN-i yoxdur: `VendorDataSource` istisna atır,
                // işçi bunu görüb SAKİTCƏ dayanır (jurnalda bir sətir qalır).
                // ─────────────────────────────────────────────────────────────────────
                services.AddSingleton<KompasOS.Infrastructure.Vendor.SupabaseTenantLicenseWriter>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantLicenseWriter>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Vendor.SupabaseTenantLicenseWriter>());
                // Buraxılış yayımı EYNİ ünvan reyestrini işlədir — iki port, bir nüsxə.
                // Ayrı nüsxə qursaydıq, «son cəhd» izi iki yerə bölünərdi.
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantUpdatePublisher>(sp =>
                    sp.GetRequiredService<KompasOS.Infrastructure.Vendor.SupabaseTenantLicenseWriter>());
                services.AddHostedService<KompasOS.Infrastructure.Vendor.TenantLicenseOutboxWorker>();
                // Sertifikatdan Master kimliyini oxuyan port + panelin giriş nöqtəsi.
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorClientCertificate,
                    KompasOS.Infrastructure.Vendor.DpapiVendorClientCertificate>();
                services.AddSingleton<KompasOS.UI.Services.IMasterPanelLauncher,
                    KompasOS.UI.Services.MasterPanelLauncher>();
                // Uzaq (vendor tərəfli) audit yolu — REAL, append-only `vendor.vendor_audit_logs`.
                // Bu port qeydiyyatsız qaldığı üçün MasterLicensePanelUseCase həll olunmurdu və
                // Master panelinin DÖRD ekranı (Tenant siyahısı, Telemetriya, Update broadcast,
                // Kill-switch sihirbazı) açılan an `InvalidOperationException` ilə düşürdü.
                // InMemory DEYİL: audit izinin proses bağlananda itməsi qəbuledilməzdir.
                services.AddSingleton<KompasOS.Core.Application.Vendor.IVendorAuditLog,
                    KompasOS.Infrastructure.Database.SupabaseVendorAuditLog>();

                // Views (UI-1..UI-6): hamısı real
                services.AddSingleton<KompasOS.UI.Views.Login.LoginView>();
                services.AddSingleton<KompasOS.UI.Views.RootControl.RootControlCenterView>();
                services.AddSingleton<KompasOS.UI.Views.Admin.AdminDashboardView>();
                services.AddSingleton<KompasOS.UI.Views.Recovery.RecoveryView>();
                services.AddSingleton<KompasOS.UI.Views.Analytics.AnalyticsView>();
                services.AddSingleton<KompasOS.UI.Views.Employees.EmployeesListView>();
                services.AddSingleton<KompasOS.UI.Views.Fines.FinesReviewView>();

                // Windows / Views
                services.AddSingleton<MainWindow>();

                // Runtime tema keçidi (light/dark/system) — %APPDATA%/KompasOS/settings.json ilə davamlı.
                // (Əvvəl bu blok təsadüfən iki dəfə yazılmışdı — dublikat silindi.)
                services.AddSingleton<KompasOS.Infrastructure.Preferences.IThemeSettingsStore,
                    KompasOS.Infrastructure.Preferences.FileThemeSettingsStore>();
                services.AddSingleton<IThemeService, ThemeService>();
                services.AddSingleton<IPerformanceMonitor, PerformanceMonitor>();
            })
            .Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("KompasOS UI başladıldı. Config: {ConfigPath}", configPath);

        // Hovuz provayderi İLK DB sorğusundan ƏVVƏL resolve olunur ki, loglama qoşulsun.
        // Əks halda ilk `DB_POOL_OPENED` / `DB_POOL_SWITCHED` hadisəsi `NullLogger`-ə düşər və
        // hovuz keçidi jurnalda görünməz — yəni DB switch-in uğursuzluğu səssiz qalar.
        _ = _host.Services.GetRequiredService<KompasOS.Infrastructure.Database.INpgsqlDataSourceProvider>();

        // ─────────────────────────────────────────────────────────────────────────────
        // HOSTU BAŞLAT — bunsuz QEYDİYYATDAN KEÇMİŞ HEÇ BİR ARXA-FON SERVİSİ İŞLƏMİR.
        //
        // BUG (bütün məhsul boyu təsir): `Host.Build()` heç nə başlatmır — o, yalnız
        // konteyneri qurur. Kod isə `.Build()`-dan sonra YALNIZ `Services.GetRequiredService`
        // çağırırdı, `StartAsync` isə heç yerdə YOX idi. Halbuki `OnExit` (bax aşağıda)
        // `StopAsync` çağırır — yəni proqram heç vaxt başlatmadığı hostu «nizamlı
        // dayandırırdı». Aşkar əlamət yox idi: nə xəta, nə log.
        //
        // `BackgroundService.ExecuteAsync`-i YALNIZ `IHost.StartAsync()` işə salır, ona görə
        // bu yeddi servis prosesin ömrü boyu BİR DƏFƏ də icra olunmurdu:
        //   OfflineBufferDrainService, PostgresOfflineBufferWorker,
        //   AnnualLeaveProvisioningWorker, ExceptionDetectionWorker,
        //   NtpSyncWorker, OneCSyncWorker, EvidenceUploadDrainService
        // Nəticə: şəbəkə kəsiləndə buferə düşən davamiyyət hadisələri şəbəkə qayıdandan
        // sonra da DB-yə köçmürdü (geri dönməz məlumat itkisi), NTP heç vaxt sorğulanmırdı
        // (cərimə «server-təsdiqli vaxt» olmadan hesablanırdı), 1C sinxronu işə düşmürdü,
        // illik məzuniyyət balansı il dönümündə açılmırdı.
        //
        // NİYƏ `Task.Run` (sinxron `GetAwaiter().GetResult()` DEYİL): `StartAsync` şəbəkəyə
        // çıxan servisləri işə salır; UI thread-də gözləsək açılış donardı — bu isə məhz
        // Python versiyasını qeyri-sabit edən donma sinfidir (CLAUDE.md). Faylda mövcud
        // `_ = Task.Run(...)` naxışı ilə eynidir (pepper preload, HealthCheck).
        //
        // NİYƏ `LogCritical`: host qalxmasa məhsul SƏSSİZCƏ yarımçıq işləyir — bu, ilk
        // növbədə diaqnoz edilməli haldır, xəbərdarlıq səviyyəsi azdır.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await _host.StartAsync().ConfigureAwait(false);
                _logger.LogInformation("HOST_STARTED — arxa fon servisləri işə düşdü.");
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex,
                    "HOST_START_FAILED — arxa fon servisləri işə düşmədi: offline drenaj, " +
                    "NTP sinxronu, 1C sinxronu və məzuniyyət provisioning-i İŞLƏMİR.");
            }
        });

        // Liquid Glass komponentləri singleton PerformanceMonitor-u static locator vasitəsilə
        // əlçatan edir (UserControl-lar DI-a çıxışı olmadıqları üçün).
        KompasOS.UI.Controls.LiquidGlass.LiquidGlassRuntime.PerformanceMonitor =
            _host.Services.GetRequiredService<IPerformanceMonitor>();

        // Saxlanmış istifadəçi tema seçimini (Light/Dark/System) UI-a tətbiq et.
        // App.xaml default olaraq Dark palitrasını mərcek edir — burada seçim
        // fərqli olarsa, MergedDictionary və MDIX BaseTheme sinxronu ilə swap olunur.
        // (Əvvəl bu blok təsadüfən iki dəfə çağırılırdı — dublikat silindi.)
        try
        {
            _host.Services.GetRequiredService<IThemeService>().Apply();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "İlkin tema tətbiqi uğursuz oldu — Dark defoltu qalır.");
        }

        // ─────────────────────────────────────────────────────────────────────
        // Route qeydiyyat + icazə policy-ləri.
        //
        // TƏHLÜKƏSİZLİK FIX: əvvəl HƏR route 2-arqumentli Register() ilə qeyd olunurdu,
        // bu isə NavigationService-də hamısına `AuthenticatedOnly` verir. Nəticədə
        // istənilən authenticated aktor (Seller belə) "root", "db-switch", "audit",
        // "dev-console" route-larına keçə bilirdi və `IsRouteVisible` onlar üçün true
        // qaytarırdı — CLAUDE.md-nin "görmək = səlahiyyət" qaydasının birbaşa pozuntusu.
        // İndi hər həssas route öz policy-si ilə qeyd olunur.
        // ─────────────────────────────────────────────────────────────────────
        var nav = (NavigationService)_host.Services.GetRequiredService<INavigationService>();


        // Cədvəl `ProductionRoutePolicies.All`-dadır — burada deyil. Səbəb: menyu ilə
        // marşrutun uyğunluğunu yoxlayan test `App`-i işə sala bilmir, ona görə siyasətlər
        // oradan oxunan yerdə saxlanılır. Bu dövr o cədvəlin YEGANƏ istehsalat istifadəçisidir.
        foreach (var r in ProductionRoutePolicies.All)
            nav.Register(r.Route, r.ViewType, r.Policy);

        // Splash: MainWindow render olana qədər brend loqosu göstərilir.
        // Capture rejimində splash lazım deyil (avtomat skrinşotlar).
        KompasOS.UI.Views.Shared.SplashWindow? splash = null;
        if (_captureMode is null)
        {
            try
            {
                splash = new KompasOS.UI.Views.Shared.SplashWindow();
                splash.ShowAndFadeIn();
                splash.UpdateStatus("Xidmətlər hazırlanır…");
            }
            catch (Exception ex)
            {
                // Splash sırf estetikdir — çökdürməməlidir.
                _logger.LogWarning(ex, "Splash göstərilə bilmədi (davam edilir).");
                splash = null;
            }
        }

        var main = _host.Services.GetRequiredService<MainWindow>();
        main.DataContext = _host.Services.GetRequiredService<ShellViewModel>();
        WireNotificationInbox(main);
        WireCompanyPicker(main);
        WireChatLauncher(main);
        // MainWindow ilk dəfə paint olunanda splash-ı fade-out et.
        if (splash is not null)
        {
            main.ContentRendered += (_, _) =>
            {
                try { splash.FadeOutAndClose(); }
                catch (Exception ex) { _logger!.LogWarning(ex, "Splash bağlana bilmədi."); }
            };
        }
        main.Show();

        // Auth gate: hazırda IsAuthenticated həmişə false başlanır (dev-mode CS0618 obsolete ilə
        // qeyd olunub) — production build-də bu qorunmuş qərar qalır. Login ekranı bütün
        // digər routate-lara girişi bloklayır (NavigationService auth guard-ı).
        var actor = _host.Services.GetRequiredService<ICurrentActorContext>();
        var snackbar = _host.Services.GetRequiredService<MaterialDesignThemes.Wpf.SnackbarMessageQueue>();

        // Python `_resolve_startup_route` ekvivalenti — SchemaMissing / SetupWizard /
        // ConfigMissing / Login yollarına branch edir (app.py:768 `_route_after_splash`).
        // Route yoxlaması fon sapında aparılır ki, splash-dan sonra donma olmasın —
        // ilkin ekran default Login-dir, route gələndə lazımsa dəyişdirilir.
        if (!actor.IsAuthenticated)
        {
            nav.NavigateTo("login");
        }

        // Açıq sessiya varkən giriş formuna keçid cəhdi SÜKUTLA udulmur: naviqasiya onu
        // bloklayır, səbəb isə yalnız jurnalda görünə bilər — çağıranın qüsurudur.
        nav.LoginWhileAuthenticatedBlocked += (_, route) =>
            _logger.LogWarning(
                "NAV_LOGIN_BLOCKED route={Route} current={Current} — sessiya açıqdır, "
                + "giriş formu göstərilmədi (çağıran səhv marşrut istəyib).",
                route, nav.CurrentRoute ?? "-");

        WireSessionTimeout(actor, nav, snackbar);
        WireLicenseGate(nav, snackbar);

        // Lisenziya POPUP-inin mezmunu. Marsrut kimi QEYDIYYATDA QALIR (kohne
        // `--capture-screens` ve diaqnostika yollari ucun), lakin blok zamani ora
        // NAVIQASIYA OLUNMUR — gorunt u shell-in ustunde ortuk kimi acilir.
        // Capture rejiminde ortuk lazim deyil: orada blok onsuz da sondurulub.
        if (_captureMode is null)
        {
            _host!.Services.GetRequiredService<ShellViewModel>().LicenseBlockedView =
                _host!.Services.GetService<KompasOS.UI.Views.Licensing.LicenseBlockedView>();
        }

        // Y-16 — UI donmasının aşkarlanması. Nəzarətçi AYRI axındadır: `PerformanceMonitor`
        // `CompositionTarget.Rendering`-ə abunə olduğu üçün UI donanda o da susurdu, yəni
        // ölçmək istədiyimiz hadisə anında alət işləmirdi.
        _uiWatchdog = new KompasOS.UI.Services.MainThreadWatchdog(
            postToUiThread: work => Dispatcher.InvokeAsync(work, System.Windows.Threading.DispatcherPriority.Background),
            log: _host!.Services.GetRequiredService<ILogger<KompasOS.UI.Services.MainThreadWatchdog>>(),
            // Nizamlı bağlanmada dispatcher növbəni dayandırır — pong gəlməməsi orada
            // NORMALDIR və «donma» kimi yazılmamalıdır (bax parametr izahı).
            uiThreadAlive: () => !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished);
        _uiWatchdog.FreezeStateChanged += (_, args) =>
        {
            // Hadisə fon axınından gəlir — UI toxunuşu marshal olunur. Donma DAVAM edərkən
            // snackbar onsuz da görünməyəcək; mesaj bərpadan sonra çatır və istifadəçi nə
            // baş verdiyini bilir (əks halda o, sadəcə «proqram bir az dondu» deyərdi).
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || !args.Recovered) return;
            d.BeginInvoke(new Action(() =>
                snackbar.Enqueue($"Proqram {args.Duration.TotalSeconds:F0} saniyə cavab vermədi — hadisə jurnala yazıldı.")));
        };
        _uiWatchdog.Start();

        // Y-63 — vendor iş stansiyasında `--master` ilə Master License Panel açılır.
        // Yoxlama proqram tam qalxandan SONRA gedir: sertifikat oxunuşu və vendor DB
        // sorğusu şəbəkəyə çıxır və splash-ı bloklamamalıdır.
        if (Array.IndexOf(e.Args, "--master") >= 0)
        {
            _ = OpenMasterPanelAsync(snackbar);
        }
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var resolver = _host.Services.GetRequiredService<IStartupRouteResolver>();
                var route = await resolver.ResolveAsync().ConfigureAwait(false);
                _logger.LogInformation("Startup route resolved: {Route}", route);
                if (route == StartupRoute.Login) return;

                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is null) return;
                await d.InvokeAsync(() =>
                {
                    switch (route)
                    {
                        case StartupRoute.SetupWizard:
                            // Tenant-də ROOT/CEO admin yoxdur — FirstRunSetupWizard aç.
                            snackbar.Enqueue("İlk quraşdırma tələb olunur — sihirbaz açılır.");
                            nav.NavigateTo("onboarding");
                            break;
                        case StartupRoute.SchemaMissing:
                            // Cədvəllər yoxdur (42P01) — sihirbaz da işləyə bilməz.
                            //
                            // Blocker #13: əvvəl BURADA yalnız snackbar çıxırdı və istifadəçi
                            // «Ctrl+Shift+K» klaviatura kombinasiyasını YADDA SAXLAMALI idi.
                            // Mesaj 4 saniyəyə itirdi, ekranda isə boş Login qalırdı — yəni
                            // yeganə davam yolu görünmür olurdu. İndi ekran özü açılır.
                            snackbar.Enqueue("Baza sxemi tətbiq olunmayıb — bərpa ekranı açılır.");
                            _logger.LogError("Startup: SCHEMA_MISSING — recovery-ə düşür.");
                            nav.NavigateTo("recovery");
                            break;
                        case StartupRoute.ConfigMissing:
                            snackbar.Enqueue("Konfiqurasiya yoxdur — bağlantı quraşdırması açılır.");
                            nav.NavigateTo("recovery");
                            break;
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Startup route yoxlaması uğursuz — Login-də qalırıq.");
            }
        });

        // Config yoxdursa istifadəçini xəbərdar et — MainWindow açıq qalır ki, Ctrl+Shift+K
        // ilə Recovery ekranına keçmək mümkün olsun. Bloklamırıq.
        if (!File.Exists(configPath))
        {
            snackbar.Enqueue("Sistem qurulmayıb — konfiqurasiya yoxdur. Ctrl+Shift+K ilə bərpa ekranını aç.");
            _logger.LogWarning("kompasos.config tapılmadı: {ConfigPath}", configPath);
        }

        // Capture mode: hər route-u ardıcıl renderlə və PNG-yə saxla.
        if (_captureMode is not null)
        {
            _ = CaptureAllViewsAsync(main, nav, _captureMode);
        }

        // Ssenari rejimi: iş gününü icra et və hesabatı yaz.
        if (_scenarioMode is not null)
        {
            _ = RunWorkdayScenarioAsync(_scenarioMode);
        }

        // QA datasetini genişləndir (yalnız çatışmayan sətirlər).
        if (_seedQa is { } targets)
        {
            _ = RunQaSeedAsync(targets.Stores, targets.Employees);
        }

        // Fon: PIN hash pepper-ini BİR DƏFƏ yüklə (SEC-005).
        // Auth bug #1: əvvəl Argon2PinHasher pepper-i lazy, sinxron `.GetAwaiter().GetResult()`
        // ilə yükləyirdi — yəni ilk PIN yoxlaması UI thread-i bloklaya bilirdi (Python-era
        // freeze bug sinfi). İndi yükləmə yalnız buradan, async olaraq baş verir; yüklənməyibsə
        // Verify aydın istisna atır və səbəb log-da görünür.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await _host.Services.GetRequiredService<IPinHasher>()
                    .PreloadAsync().ConfigureAwait(false);
                _logger.LogInformation("PIN hash pepper yükləndi (SEC-005).");
            }
            catch (Exception ex)
            {
                // Bloklamırıq: config hələ yoxdursa (onboarding) bu normaldır. PIN axını
                // pepper olmadan onsuz da aydın istisna ilə dayanacaq.
                _logger.LogWarning(ex, "PIN pepper preload uğursuz — PIN girişi config gələnə qədər işləməyəcək.");
            }
        });

        // Fon: Supabase HealthCheck (SPEC FAZA 5 tələbi — real bağlantı sınağı).
        // Uğursuz olsa, snackbar-la xəbərdar et — offline buffer dizayn qaydasıdır, bloklamırıq.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var db = _host.Services.GetRequiredService<ISupabaseService>();
                var health = await db.HealthCheckAsync().ConfigureAwait(false);
                _logger.LogInformation("Supabase HealthCheck: healthy={Healthy}, msg={Msg}", health.IsHealthy, health.DiagnosticMessage ?? "-");
                if (!health.IsHealthy)
                {
                    var d = System.Windows.Application.Current?.Dispatcher;
                    if (d is not null)
                        await d.InvokeAsync(() => snackbar.Enqueue("DB bağlantısı: hazırda offline (yalnız kioskda çalışır)"));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "HealthCheck exception (bu baseline-də normaldır — config hələ yoxdur).");
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is not null)
                    await d.InvokeAsync(() => snackbar.Enqueue("DB bağlantısı: hazırda offline (yalnız kioskda çalışır)"));
            }
        });

        base.OnStartup(e);
    }

    /// <summary>
    /// Y-06 — SEC-011 sessiya müddətinin İKİ ucunu bağlayır:
    /// <list type="number">
    /// <item><b>Aktivlik:</b> hər klaviatura/siçan hadisəsi hərəkətsizlik sayğacını sıfırlayır.
    ///       <c>InputManager.PreProcessInput</c> istifadə olunur, çünki o, BÜTÜN pəncərələr
    ///       və bütün elementlər üzrə tək nöqtədir — hər ekranda əl ilə abunə yazsaydıq,
    ///       yeni ekran əlavə edən hər kəs onu unudanda sessiya vaxtından əvvəl bağlanardı.</item>
    /// <item><b>Bitmə:</b> müddət dolanda və ya sessiya uzaqdan ləğv olunanda istifadəçi
    ///       çıxarılır, login ekranına qaytarılır və SƏBƏB göstərilir. Səbəbsiz «birdən login
    ///       ekranı açıldı» hadisəsi istifadəçi üçün qüsur kimi görünərdi.</item>
    /// </list>
    /// <para>
    /// Hadisə fon taymerindən gəlir — UI toxunuşları <c>Dispatcher</c>-ə marshal olunur.
    /// </para>
    /// </summary>
    /// <summary>
    /// Y-63 — Master License Panel-i açır. İKİ addımlı icazə
    /// (<see cref="Services.IMasterPanelLauncher"/>) uğurlu olarsa pəncərə açılır; əks halda
    /// SƏBƏB göstərilir və proqram adi rejimdə davam edir.
    /// <para>
    /// <b>Niyə proqram bağlanmır:</b> vendor mühəndisi eyni maşında həm müştəri tenant-ına,
    /// həm də panelə baxa bilər. Rədd halında proqramı bağlamaq sadəcə diaqnostikanı
    /// çətinləşdirərdi — səbəb ekranda görünmədən proses ölərdi.
    /// </para>
    /// </summary>
    private async Task OpenMasterPanelAsync(MaterialDesignThemes.Wpf.SnackbarMessageQueue snackbar)
    {
        try
        {
            var launcher = _host!.Services.GetRequiredService<Services.IMasterPanelLauncher>();
            var access = await launcher.AuthorizeAsync().ConfigureAwait(true);

            if (!access.IsAuthorized)
            {
                _logger.LogWarning("MASTER_PANEL_NOT_OPENED outcome={Outcome} reason={Reason}",
                    access.Outcome, access.ReasonAz);
                snackbar.Enqueue($"Master panel açılmadı: {access.ReasonAz}");
                return;
            }

            var window = _host.Services.GetRequiredService<Views.Master.MasterLicensePanelHostWindow>();
            window.Show();
            _logger.LogInformation("MASTER_PANEL_OPENED");
        }
        catch (Exception ex)
        {
            // `async void` DEYİL — `_ = OpenMasterPanelAsync(...)` ilə çağırılır və bütün
            // istisnalar BURADA tutulur; sızsaydı `UnobservedTaskException` ilə proses ölərdi.
            _logger.LogError(ex, "MASTER_PANEL_OPEN_FAILED");
            snackbar.Enqueue("Master panel açılmadı — jurnala baxın.");
        }
    }

    /// <summary>
    /// Lisenziya qapısını naviqasiyaya bağlayır: vəziyyət «istifadə edilə bilməz» olan kimi
    /// tətbiq bloklama ekranına keçir, bərpa olunanda isə geri qayıdır.
    ///
    /// <para>
    /// <b>Niyə burada, ViewModel-də deyil:</b> qərar TƏK yerdə verilməlidir. Bloklama ekranı
    /// da özü buraxılış qərarı versəydi, iki tərəf fərqli nəticəyə gələ bilərdi — ekran
    /// «keçdi» sanar, naviqasiya isə bloklanmış qalardı.
    /// </para>
    /// <para>
    /// <b>Niyə `--capture-screens`-də söndürülür:</b> skrinşot rejimi bütün marşrutları
    /// ardıcıl gəzir; bloklama işə düşsəydi hər kadr bloklama ekranını göstərərdi.
    /// </para>
    /// </summary>
    private void WireLicenseGate(NavigationService nav, MaterialDesignThemes.Wpf.SnackbarMessageQueue snackbar)
    {
        if (_captureMode is not null) return;

        var gate = _host!.Services.GetService<KompasOS.UI.Services.ILicenseGate>();
        if (gate is null)
        {
            _logger.LogWarning("ILicenseGate qeydiyyatdan keçməyib — lisenziya tətbiq olunmur.");
            return;
        }

        // Blok açılanda hara qayıtmaq lazım olduğunu bilmək üçün sessiya vəziyyəti lazımdır.
        var actor = _host!.Services.GetRequiredService<KompasOS.UI.Services.ICurrentActorContext>();

        // «Bərpa olundu» bildirişi YALNIZ həqiqətən bloklu vəziyyətdən çıxanda göstərilir.
        // Əvvəl bu, cari marşrutun `license-blocked` olub-olmamasından asılı idi — popup
        // naxışında marşrut dəyişmədiyi üçün artıq öz bayrağımızı saxlayırıq.
        var wasBlocked = gate.IsBlocked;

        gate.Changed += (_, _) =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null) return;
            d.BeginInvoke(new Action(() =>
            {
                try
                {
                    // NAVİQASİYA TOXUNULMUR — bax `MainWindow.xaml`-dakı popup qatı.
                    // Əvvəl burada `nav.NavigateTo("license-blocked")` vardı: istifadəçi
                    // işlədiyi ekranı itirirdi və blok açılanda kod onu geri sürükləməyə
                    // çalışırdı (sessiya yoxdursa login-ə atırdı). Popup bu problemi
                    // tamamilə aradan qaldırır: ekran yerində qalır, üstünə örtük düşür.
                    if (gate.IsBlocked)
                    {
                        _logger.LogWarning(
                            "LICENSE_BLOCK_ENGAGED marşrut={Route} — {Text}",
                            nav.CurrentRoute ?? "-", gate.StatusText);
                    }
                    else if (wasBlocked)
                    {
                        _logger.LogInformation("LICENSE_BLOCK_RELEASED — {Text}", gate.StatusText);
                        snackbar.Enqueue("Lisenziya yenidən aktivdir.");
                    }
                    wasBlocked = gate.IsBlocked;
                }
                catch (Exception ex)
                {
                    // Naviqasiya nasazlığı tətbiqi ÖLDÜRMƏMƏLİDİR: `Changed` arxa-fon
                    // axınından gəlir və buradan sızan istisna `UnobservedTaskException`
                    // ilə prosesi bağlayardı.
                    _logger.LogError(ex, "LICENSE_GATE_NAVIGATION_FAILED");
                }
            }));
        };
    }

    private void WireSessionTimeout(
        ICurrentActorContext actor,
        INavigationService nav,
        MaterialDesignThemes.Wpf.SnackbarMessageQueue snackbar)
    {
        var lifecycle = _host!.Services.GetService<KompasOS.UI.Services.ISessionLifecycle>();
        if (lifecycle is null)
        {
            _logger.LogWarning("ISessionLifecycle qeydiyyatdan keçməyib — sessiya müddəti tətbiq olunmur.");
            return;
        }

        System.Windows.Input.InputManager.Current.PreProcessInput += (_, args) =>
        {
            // Yalnız HƏQİQİ istifadəçi hərəkəti sayılır. `InputManager` daxili
            // (məs. fokus/keşlənmiş) hadisələri də ötürür; onları saysaydıq, boş dayanan
            // ekran öz-özünə «aktiv» görünər və hərəkətsizlik heç vaxt işə düşməzdi.
            if (args.StagingItem?.Input is System.Windows.Input.MouseButtonEventArgs
                or System.Windows.Input.KeyEventArgs
                or System.Windows.Input.TextCompositionEventArgs)
            {
                lifecycle.NotifyActivity();
            }
        };

        // SİSTEM SƏVİYYƏLİ HƏRƏKƏT. Yuxarıdakı `InputManager` yalnız BU pəncərəyə düşən
        // hadisəni görür; satıcı isə iş vaxtının çoxunu 1C-də keçirir və KompasOS arxa
        // planda qalır. Yalnız proqram daxilində ölçsəydik, kompüterin qarşısında oturub
        // işləyən adamı «hərəkətsiz» sayıb çıxarardıq (bax `SystemIdleProbe`).
        _systemIdleProbe = new KompasOS.UI.Services.SystemIdleProbe(
            lifecycle,
            _host!.Services.GetRequiredService<ILogger<KompasOS.UI.Services.SystemIdleProbe>>());
        _systemIdleProbe.Start();

        lifecycle.SessionEnded += (_, ended) =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null) return;
            d.BeginInvoke(new Action(() =>
            {
                _logger.LogInformation("SESSION_TIMEOUT_SIGNOUT reason={Reason}", ended.Reason);
                actor.SignOut();
                nav.NavigateTo("login");
                snackbar.Enqueue(ended.MessageAz);
            }));
        };
    }

    /// <summary>
    /// Bağlanma müddəti. Arxa fon servisləri (sübut yükləmə növbəsi, offline bufer drenajı)
    /// cari dövrəni bitirmək üçün vaxt alır; sonsuz gözləmə isə proqramı «bağlanmır»
    /// vəziyyətində saxlayardı.
    /// </summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.LogInformation("KompasOS UI dayandırılır.");

        // Y-16 — nəzarətçi host-dan ƏVVƏL dayandırılır: bağlanma zamanı UI növbəsi
        // onsuz da yavaşlayır və nəzarətçi yalançı «donma» yazardı.
        _uiWatchdog?.Dispose();
        _uiWatchdog = null;

        // Açıq sessiya SERVERDƏ bitirilir — host dayanmazdan ƏVVƏL, çünki ləğv bazaya yazır
        // və kirayəçi kontekstini (daxil olmuş aktor) tələb edir. Əvvəl pəncərəni bağlamaq
        // sessiyanı «Açıq sessiyalar»da 15 dəqiqə açıq qoyurdu (bax `SessionOnExit`).
        SessionOnExit.End(
            _host?.Services.GetService<ISessionLifecycle>(), _logger);

        // BUG FIX: əvvəl yalnız `_host?.Dispose()` çağırılırdı. `IHost.Dispose()` hosted
        // servislərin `StopAsync`-ini İCRA ETMİR — yəni `EvidenceUploadDrainService` və
        // `OfflineBufferDrainService` dayandırma siqnalını HEÇ VAXT almırdı: dövrələri
        // proses ölənə qədər davam edir, yarımçıq DB/şəbəkə əməliyyatları isə təmiz
        // ləğv əvəzinə kobud kəsilirdi (yazılmaqda olan sətir yarımçıq qala bilər).
        //
        // İndi əvvəlcə nizamlı dayandırma, sonra Dispose. Timeout məcburidir: bir servis
        // ilişsə proqram bağlanmayıb prosesdə qalardı — istifadəçi üçün bu, «pəncərə
        // bağlandı, proqram hələ işləyir» kimi görünür.
        try
        {
            if (_host is not null)
                _host.StopAsync(ShutdownTimeout).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // Bağlanma xətası proqramın çıxışını bloklamamalıdır — loglanır və davam edilir.
            _logger?.LogWarning(ex, "Arxa fon servisləri nizamlı dayandırıla bilmədi.");
        }

        _host?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>
    /// `--onboard-config` rejimi: env-dən DSN + Supabase açarları oxuyub şifrəli config yazır.
    /// Env dəyişənləri:
    ///   KOMPASOS_ONBOARD_PG_DSN         — Postgres pooler DSN
    ///   KOMPASOS_ONBOARD_TENANT_ID      — bu quraşdırmanın şirkət kimliyi
    ///   KOMPASOS_ONBOARD_SUPABASE_URL   — Supabase REST URL (istəyə bağlı)
    ///   KOMPASOS_ONBOARD_SUPABASE_ANON  — anon açar (istəyə bağlı)
    ///   KOMPASOS_ONBOARD_DEVICE_UUID    — cihaz UUID (yoxdursa yeni yaradılır)
    ///
    /// <para>
    /// <b>Məntiq artıq burada DEYİL.</b> Yoxlama + yazma
    /// <see cref="Infrastructure.Security.OnboardingConfigService"/>-dədir, çünki EYNİ
    /// əməliyyat Bərpa ekranındakı «Bağlantı Quraşdırması» panelindən də çağırılır —
    /// müştəri terminal açmadan bazaya qoşula bilsin. Bu metod indi yalnız üç iş görür:
    /// env oxumaq, servisi çağırmaq, nəticəni <c>onboard.log</c>-a yazmaq.
    /// </para>
    ///
    /// <para>
    /// <b>DSN əvvəlcə YOXLANILIR.</b> Əvvəl verilən sətir olduğu kimi yazılırdı; bir hərf
    /// səhv olsa fayl yenə «uğurla» yazılır, səhv isə növbəti açılışda tamam başqa mesajla
    /// üzə çıxırdı. İndi probe uğursuz olsa da yazı DAVAM EDİR (operator şəbəkəsiz maşında
    /// config hazırlaya bilər), lakin nəticə log-da AÇIQ xəbərdarlıq kimi görünür.
    /// </para>
    /// </summary>
    private static void RunOnboardMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "onboard.log");
        var lines = new System.Collections.Generic.List<string>
        {
            $"[onboard {DateTime.UtcNow:o}] başladı",
        };
        try
        {
            var pgDsn = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_PG_DSN");
            var tenantIdRaw = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_TENANT_ID");
            System.Guid? tenantId = null;
            if (!string.IsNullOrWhiteSpace(tenantIdRaw) && System.Guid.TryParse(tenantIdRaw, out var t)) tenantId = t;
            var supaUrl = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_SUPABASE_URL");
            var supaAnon = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_SUPABASE_ANON");
            var deviceUuid = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_DEVICE_UUID");

            lines.Add($"PG_DSN qeyd olunub: {!string.IsNullOrWhiteSpace(pgDsn)}");
            lines.Add($"TENANT_ID qeyd olunub: {tenantId is not null}");
            lines.Add($"SUPABASE_URL qeyd olunub: {!string.IsNullOrWhiteSpace(supaUrl)}");
            lines.Add($"SUPABASE_ANON qeyd olunub: {!string.IsNullOrWhiteSpace(supaAnon)}");

            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());

            // Hovuz ötürülmür: proses bu rejimdən sonra onsuz da bitir, hovuzu qurmaq
            // isə yalnız artıq bağlantı açardı.
            //
            // Miqrasiya runner-i İSƏ ötürülür — `--onboard-config` quraşdırıcının çağırdığı
            // yoldur, yəni məhz orada sxemin qurulması lazımdır. UI qeydiyyatı ilə eyni
            // davranış (bax `ConfigureServices`): iki yol arasında fərq qalsaydı, operator
            // hansı üsulu seçdiyinə görə fərqli nəticə alardı.
            var svc = new Infrastructure.Security.OnboardingConfigService(
                mgr,
                dataSource: null,
                log: null,
                migrations: new Infrastructure.Database.SqlMigrationRunner(
                    mgr, NullLogger<Infrastructure.Database.SqlMigrationRunner>.Instance),
                cipher: Infrastructure.Security.SecretCipher.Default(),
                existingCredentials: Infrastructure.Security.OnboardingConfigService.HasExistingCredentialsAsync);

            // QURAŞDIRMA PAKETİ (2026-09-28): `KOMPASOS_ONBOARD_BUNDLE=<fayl>` + `_BUNDLE_CODE` —
            // DSN, şirkət, pepper və sirr açarı paketdən gəlir, yəni ikinci kompüter birinci ilə eynidir.
            var bundlePath = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_BUNDLE");
            if (!string.IsNullOrWhiteSpace(bundlePath))
            {
                lines.Add($"PAKET: {Path.GetFileName(bundlePath)}");
                var fromBundle = svc.ApplyInstallBundleAsync(
                    File.ReadAllBytes(bundlePath),
                    Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_BUNDLE_CODE") ?? string.Empty)
                    .GetAwaiter().GetResult();
                lines.Add(fromBundle.Saved ? $"NƏTİCƏ: {fromBundle.MessageAz}" : $"XETA: {fromBundle.MessageAz}");
                foreach (var d in fromBundle.Details) lines.Add($"  {d}");
                return;
            }

            if (!string.IsNullOrWhiteSpace(pgDsn))
            {
                var probe = svc.ProbeAsync(pgDsn).GetAwaiter().GetResult();
                lines.Add($"Yoxlama: {probe.MessageAz}");
                foreach (var d in probe.Details) lines.Add($"  {d}");
                if (!probe.CanConnect)
                    lines.Add("XƏBƏRDARLIQ: bağlantı qurulmadı — config yenə də yazılır, " +
                              "lakin proqram açılanda eyni səhvi verəcək.");
            }

            var result = svc.ApplyAsync(new Core.Interfaces.OnboardingRequest(
                PostgresDsn: pgDsn,
                TenantId: tenantId,
                SupabaseUrl: supaUrl,
                SupabaseAnonKey: supaAnon,
                DeviceUuid: deviceUuid,
                // Fövqəladə hal: pepper həmişəlik itib, hamının parolu sıfırlanacaq — operator açıq deyir.
                ForceNewPepper: Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_NEW_PEPPER") == "1")).GetAwaiter().GetResult();

            lines.Add(result.Saved ? $"NƏTİCƏ: {result.MessageAz}" : $"XETA: {result.MessageAz}");
            foreach (var d in result.Details) lines.Add($"  {d}");

            if (result.Saved && result.TenantIdMissing)
            {
                lines.Add("  Düzəliş: KOMPASOS_ONBOARD_TENANT_ID mühit dəyişəni ilə yenidən işə salın, məsələn:");
                lines.Add("    $env:KOMPASOS_ONBOARD_TENANT_ID = \"<tenant-uuid>\"");
                lines.Add("    & KompasOS.UI.exe --onboard-config");
            }
        }
        catch (Exception ex)
        {
            // ex.Message DSN sətirini (parol daxil) əks etdirə bilər — yalnız tip.
            lines.Add($"XETA: {ex.GetType().Name} (mətn redaksiya olunub — DSN sızmasın)");
        }
        finally
        {
            try { File.WriteAllLines(diagPath, lines); } catch (Exception logEx) { System.Diagnostics.Trace.WriteLine($"[KompasOS.OnboardLog] {logEx}"); }
        }
    }

    /// <summary>
    /// `--dump-schema` rejimi: config-dan DSN oxu, DB-dən metadata çıxar, JSON-a yaz.
    /// </summary>
    /// <summary>
    /// `--apply-migrations` — paketlə gələn SQL miqrasiyalarını sıra ilə tətbiq edir.
    ///
    /// <para>
    /// <b>WinExe olduğu üçün konsola yazmır</b> (bax faylın digər CLI rejimləri) — nəticə
    /// <c>%PROGRAMDATA%\KompasOS\apply-migrations.log</c> faylına yazılır. Operator
    /// «nə oldu?» sualına məhz oradan cavab alır.
    /// </para>
    /// </summary>
    private static async System.Threading.Tasks.Task RunApplyMigrationsMode(string configPath, string[] args)
    {
        var dir = Path.GetDirectoryName(configPath) ?? ".";
        var logPath = Path.Combine(dir, "apply-migrations.log");
        var diag = new System.Collections.Generic.List<string>
        {
            $"[apply-migrations {DateTime.UtcNow:o}] başladı",
        };

        try
        {
            // Qovluq: açıq verilən > `.exe`-nin yanındakı `migrations\`.
            var idx = Array.IndexOf(args, "--migrations-dir");
            var migrationsDir = idx >= 0 && idx + 1 < args.Length
                ? args[idx + 1]
                : Path.Combine(AppContext.BaseDirectory, "migrations");

            diag.Add($"Miqrasiya qovluğu: {migrationsDir}");

            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var runner = new Infrastructure.Database.SqlMigrationRunner(
                mgr, NullLogger<Infrastructure.Database.SqlMigrationRunner>.Instance);

            // BAZA SXEMİ QAPISI — avtomatik quraşdırma yolu ilə EYNİ qərar.
            //
            // Nə sınmışdı: qapı yalnız `OnboardingConfigService`-in içində vardı, bu
            // operator əmri isə ondan TAMAMİLƏ kənarda idi — doldurulmuş bazada
            // `00-base-schema.sql` yenidən icra olunurdu (86 funksiya CREATE OR REPLACE,
            // 104 policy DROP/yenidən yaradılır). Sətirlər itmir, lakin mövcud davranış
            // sükutla baza vəziyyətinə qaytarılır və sonrakı delta sınsa iz qalmır.
            var exclude = await runner.BaseSchemaExclusionAsync().ConfigureAwait(false);
            if (exclude is not null &&
                File.Exists(Path.Combine(migrationsDir, Infrastructure.Database.SqlMigrationRunner.BaseSchemaFileName)))
            {
                diag.Add($"Baza BOŞ DEYİL — `{Infrastructure.Database.SqlMigrationRunner.BaseSchemaFileName}` "
                         + "ATLANDI (mövcud funksiya/policy-lər qorunur). Yalnız artımlı miqrasiyalar tətbiq olunur.");
            }

            var results = await runner.ApplyAllAsync(migrationsDir, default, exclude).ConfigureAwait(false);

            var appliedCount = 0;
            var failed = false;
            foreach (var r in results)
            {
                if (r.Applied) { appliedCount++; diag.Add($"  TƏTBİQ OLUNDU  {r.FileName}"); }
                else if (r.Skipped) diag.Add($"  artıq var       {r.FileName}");
                else { failed = true; diag.Add($"  XƏTA            {r.FileName}: {r.Error}"); }

                if (r.Warning is not null) diag.Add($"                  DİQQƏT: {r.Warning}");
            }

            diag.Add(failed
                ? $"NƏTİCƏ: DAYANDI — {appliedCount} tətbiq olundu, sonrakılar icra EDİLMƏDİ. " +
                  "Xətanı düzəldib əmri təkrarlayın (tətbiq olunanlar atlanacaq)."
                : $"NƏTİCƏ: OK — {appliedCount} yeni miqrasiya tətbiq olundu, " +
                  $"{results.Count - appliedCount} artıq mövcud idi.");
        }
        catch (Exception ex)
        {
            diag.Add("XƏTA: " + ex);
        }
        finally
        {
            try { File.WriteAllLines(logPath, diag); }
            catch (Exception ioEx) { System.Diagnostics.Trace.WriteLine($"[apply-migrations] {ioEx}"); }
        }
    }

    /// <summary>
    /// `--restore-backup` — bax <c>OnStartup</c>-dakı şərh. DSN və şifrə jurnala yazılmır.
    /// </summary>
    private static async System.Threading.Tasks.Task RunRestoreBackupMode(string configPath, string[] args)
    {
        var dir = Path.GetDirectoryName(configPath) ?? ".";
        var logPath = Path.Combine(dir, "restore-backup.log");
        var diag = new System.Collections.Generic.List<string> { $"[restore-backup {DateTime.UtcNow:o}] başladı" };

        try
        {
            var idx = Array.IndexOf(args, "--restore-backup");
            var file = idx + 1 < args.Length ? args[idx + 1] : null;
            var password = Environment.GetEnvironmentVariable("KOMPASOS_RESTORE_PASSWORD");
            var dsn = Environment.GetEnvironmentVariable("KOMPASOS_RESTORE_TARGET_DSN");
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(dsn))
            {
                diag.Add("NƏTİCƏ: BAŞLAMADI — fayl arqumenti, KOMPASOS_RESTORE_PASSWORD və KOMPASOS_RESTORE_TARGET_DSN məcburidir.");
                return;
            }

            var migIdx = Array.IndexOf(args, "--migrations-dir");
            var migrationsDir = migIdx >= 0 && migIdx + 1 < args.Length
                ? args[migIdx + 1]
                : Path.Combine(AppContext.BaseDirectory, "migrations");
            diag.Add($"Fayl: {file}");
            diag.Add($"Miqrasiya qovluğu: {migrationsDir}");

            var service = new Infrastructure.Backup.TenantRestoreService(
                Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, migrationsDir);
            // UI thread burada bloklanıb (GetResult) — Progress<T> ona post etsəydi mesajlar itərdi.
            var progress = new InlineProgress(message => { lock (diag) diag.Add("  " + message); });
            var result = await service.RestoreAsync(file!, password!, dsn!, progress).ConfigureAwait(false);

            diag.Add($"Bərpa olundu: şirkət {result.TenantId}, {result.TableCount} cədvəl, {result.RowCount} sətir, " +
                     $"nüsxə anı {result.SnapshotAtUtc:yyyy-MM-dd HH:mm:ss} UTC, pepper {(result.Pepper?.Current is { Length: > 0 } ? "var" : "YOXDUR")}.");
            foreach (var note in result.Notes) diag.Add("  QEYD: " + note);

            if (Environment.GetEnvironmentVariable("KOMPASOS_RESTORE_SWITCH") == "1")
            {
                var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
                var onboarding = new Infrastructure.Security.OnboardingConfigService(
                    mgr, null, NullLogger<Infrastructure.Security.OnboardingConfigService>.Instance,
                    new Infrastructure.Database.SqlMigrationRunner(mgr, NullLogger<Infrastructure.Database.SqlMigrationRunner>.Instance),
                    migrationsDir);
                var applied = await onboarding.ApplyAsync(new Core.Interfaces.OnboardingRequest(
                    PostgresDsn: dsn, TenantId: result.TenantId, RestoredPepper: result.Pepper, SecretKey: result.SecretKey)).ConfigureAwait(false);
                diag.Add(applied.Saved
                    ? "Config bərpa olunmuş bazaya yönəldildi."
                    : "Config YAZILMADI: " + applied.MessageAz);
                foreach (var d in applied.Details) diag.Add("    " + d);
            }

            diag.Add("NƏTİCƏ: OK");
        }
        catch (Core.Interfaces.BackupWrongPasswordException)
        {
            diag.Add("NƏTİCƏ: DAYANDI — bərpa şifrəsi bu nüsxəni açmır.");
        }
        catch (Core.Interfaces.BackupException ex)
        {
            diag.Add("NƏTİCƏ: DAYANDI — " + ex.Message);
        }
        catch (Exception ex)
        {
            diag.Add("XƏTA: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            try { lock (diag) File.WriteAllLines(logPath, diag); }
            catch (Exception ioEx) { System.Diagnostics.Trace.WriteLine($"[restore-backup] {ioEx}"); }
        }
    }

    /// <summary>Sinxron IProgress — CLI rejimində sinxronizasiya konteksti yoxdur (UI thread bloklanıb).</summary>
    private sealed class InlineProgress : IProgress<string>
    {
        private readonly Action<string> _report;
        public InlineProgress(Action<string> report) => _report = report;
        public void Report(string value) => _report(value);
    }

    private static async System.Threading.Tasks.Task RunDumpSchemaMode(string configPath)
    {
        var outPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "schema-snapshot.json");
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "dump-schema.log");
        var diag = new System.Collections.Generic.List<string>
        {
            $"[dump-schema {DateTime.UtcNow:o}] başladı"
        };
        try
        {
            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
            {
                diag.Add("Config və ya PostgresDsn yoxdur.");
                return;
            }

            var nb = new Npgsql.NpgsqlConnectionStringBuilder();
            var uri = new Uri(cfg.PostgresDsn!);
            nb.Host = uri.Host;
            nb.Port = uri.Port > 0 ? uri.Port : 5432;
            nb.Database = uri.AbsolutePath.TrimStart('/');
            var parts = uri.UserInfo.Split(':', 2);
            nb.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) nb.Password = Uri.UnescapeDataString(parts[1]);
            nb.SslMode = Npgsql.SslMode.Require;

            await using var conn = new Npgsql.NpgsqlConnection(nb.ConnectionString);
            await conn.OpenAsync().ConfigureAwait(false);
            diag.Add("Postgres qoşuldu.");

            var snapshot = new System.Collections.Generic.Dictionary<string, object?>();

            // Görünən sxemalar
            snapshot["schemas"] = await ReadListAsync(conn,
                "SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname != 'information_schema' ORDER BY nspname");
            diag.Add($"görünən sxema sayı: {((System.Collections.Generic.List<string>)snapshot["schemas"]!).Count}");

            // Cədvəllər (bütün user-sxemaları)
            snapshot["tables"] = await ReadListAsync(conn,
                "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1");
            diag.Add($"cədvəl sayı: {((System.Collections.Generic.List<string>)snapshot["tables"]!).Count}");

            // Sütunlar — `kompasos` və `vendor` sxemaları üçün TAM tərif.
            // Bunsuz repository yazarkən sütun adları/tipləri təxmin edilməli olurdu;
            // indi sxem faktiki mənbədir. Sirr YOXDUR — yalnız metadata (ad, tip, nullable).
            snapshot["columns"] = await ReadDictListAsync(conn, @"
                SELECT table_schema, table_name, column_name, data_type,
                       is_nullable, column_default, ordinal_position
                FROM information_schema.columns
                WHERE table_schema IN ('kompasos','vendor')
                ORDER BY table_schema, table_name, ordinal_position");
            diag.Add($"sütun cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["columns"]!).Count}");

            // Primary key / unique məhdudiyyətlər — idempotentlik açarları və upsert üçün.
            snapshot["constraints"] = await ReadDictListAsync(conn, @"
                SELECT tc.table_schema, tc.table_name, tc.constraint_name, tc.constraint_type,
                       kcu.column_name, kcu.ordinal_position
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON kcu.constraint_name = tc.constraint_name
                 AND kcu.table_schema = tc.table_schema
                WHERE tc.table_schema IN ('kompasos','vendor')
                  AND tc.constraint_type IN ('PRIMARY KEY','UNIQUE','FOREIGN KEY')
                ORDER BY tc.table_schema, tc.table_name, tc.constraint_name, kcu.ordinal_position");
            diag.Add($"məhdudiyyət cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["constraints"]!).Count}");

            // İndekslər — UNIQUE indeks çox vaxt CONSTRAINT kimi deyil, birbaşa indeks kimi
            // yaradılır və `table_constraints`-də görünmür. İdempotentlik açarlarının
            // həqiqətən qorunub-qorunmadığını yalnız buradan bilmək olar.
            snapshot["indexes"] = await ReadDictListAsync(conn, @"
                SELECT schemaname AS schema_name, tablename AS table_name,
                       indexname AS index_name, indexdef AS definition
                FROM pg_indexes
                WHERE schemaname IN ('kompasos','vendor')
                ORDER BY schemaname, tablename, indexname");
            diag.Add($"indeks cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["indexes"]!).Count}");

            // CHECK məhdudiyyətləri — domen invariantlarının DB tərəfdə də qorunub
            // qorunmadığını göstərir (CLAUDE.md: ikitərəfli müdafiə).
            snapshot["checks"] = await ReadDictListAsync(conn, @"
                SELECT n.nspname AS schema_name, t.relname AS table_name,
                       c.conname AS constraint_name,
                       pg_get_constraintdef(c.oid) AS definition
                FROM pg_constraint c
                JOIN pg_class t ON t.oid = c.conrelid
                JOIN pg_namespace n ON n.oid = t.relnamespace
                WHERE c.contype = 'c' AND n.nspname IN ('kompasos','vendor')
                ORDER BY n.nspname, t.relname, c.conname");
            diag.Add($"check cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["checks"]!).Count}");

            // Cari istifadəçi + rol məlumatı
            snapshot["current_user"] = await ReadScalarAsync(conn, "SELECT current_user");
            snapshot["current_schemas"] = await ReadListAsync(conn, "SELECT unnest(current_schemas(true))");
            snapshot["search_path"] = await ReadScalarAsync(conn, "SHOW search_path");

            // Enum tipləri (biznes enum-larının SPEC ilə üst-üstə düşməsi üçün)
            snapshot["enums"] = await ReadListAsync(conn,
                "SELECT t.typname FROM pg_type t JOIN pg_namespace n ON n.oid=t.typnamespace WHERE t.typcategory='E' AND n.nspname='public' ORDER BY t.typname");

            // Enum DƏYƏRLƏRİ (`kompasos` + `vendor` + `public`). Sütun tipi `USER-DEFINED`
            // görünəndə hansı sətirlərin qəbul edildiyini bilmək ŞƏRTDİR — əks halda
            // `'X'::kompasos.<enum>` cast-ı runtime-da 22P02 ilə çökür. Sirr yoxdur.
            snapshot["enum_values"] = await ReadDictListAsync(conn, @"
                SELECT n.nspname AS schema_name,
                       t.typname  AS enum_name,
                       e.enumlabel AS value,
                       e.enumsortorder AS sort_order
                FROM pg_type t
                JOIN pg_namespace n ON n.oid = t.typnamespace
                JOIN pg_enum e ON e.enumtypid = t.oid
                WHERE t.typcategory = 'E'
                  AND n.nspname IN ('kompasos','vendor','public')
                ORDER BY n.nspname, t.typname, e.enumsortorder");
            diag.Add($"enum dəyər cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["enum_values"]!).Count}");

            // permission_flags — 64 can_* flag üçün mənbə-həqiqət (kompasos sxemasında)
            snapshot["permission_flags"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.permission_flags ORDER BY 1");
            diag.Add($"permission_flags cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["permission_flags"]!).Count}");

            // position_permissions — hər rol/vəzifə üçün defolt flag dəsti
            snapshot["position_permissions"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.position_permissions ORDER BY 1, 2");
            diag.Add($"position_permissions cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["position_permissions"]!).Count}");

            // system_limits — 232 ROOT parametri
            snapshot["system_limits"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.system_limits ORDER BY 1");
            diag.Add($"system_limits cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["system_limits"]!).Count}");

            var json = System.Text.Json.JsonSerializer.Serialize(snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(outPath, json).ConfigureAwait(false);
            diag.Add($"snapshot yazıldı: {outPath}");
        }
        catch (Exception ex)
        {
            // ex.Message DSN sətirini (parol daxil) əks etdirə bilər — yalnız tip.
            diag.Add($"XETA: {ex.GetType().Name} (mətn redaksiya olunub — DSN sızmasın)");
        }
        finally
        {
            try { File.WriteAllLines(diagPath, diag); } catch (Exception logEx) { System.Diagnostics.Trace.WriteLine($"[KompasOS.DiagLog] {logEx}"); }
        }
    }

    /// <summary>
    /// `--dump-employees` rejimi: kompasos.employees cədvəlində olan sətirləri sadə mətn
    /// log-a yazır (pin_hash HEÇ VAXT görünmür — `<redacted>` ilə əvəz olunur).
    /// </summary>
    private static async System.Threading.Tasks.Task RunDumpEmployeesMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "employees-dump.log");
        var diag = new System.Collections.Generic.List<string> { $"[dump-employees {DateTime.UtcNow:o}] başladı" };
        try
        {
            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) { diag.Add("Config və ya PostgresDsn yoxdur."); return; }

            // ─────────────────────────────────────────────────────────────────────
            // ƏN VACİB SƏTİR: bu quraşdırma HANSI tenant-ə bağlıdır.
            // Login sorğusu `WHERE username = @u AND e.tenant_id = @t` şəklindədir və
            // `@t` MƏHZ bu dəyərdir. Config-in tenant-i işçinin tenant-i ilə uyğun
            // gəlmirsə, hesab bazada mövcud olsa BELƏ login «tapılmadı» qaytarır —
            // dump isə bütün tenant-lərin işçilərini göstərdiyi üçün hər şey sağlam
            // görünürdü. Uyğunsuzluq aşağıda AÇIQ yazılır.
            // ─────────────────────────────────────────────────────────────────────
            diag.Add($"config.TenantId = {(cfg.TenantId is Guid ct ? ct.ToString() : "(NULL — login bütün hesabları rədd edəcək)")}");
            diag.Add($"config.HashPepper təyin edilib: {!string.IsNullOrEmpty(cfg.HashPepper)}");

            var connStr = Infrastructure.Database.DsnConverter.ToNpgsql(cfg.PostgresDsn!);
            await using var conn = new Npgsql.NpgsqlConnection(connStr);
            await conn.OpenAsync().ConfigureAwait(false);
            diag.Add("Postgres qoşuldu.");

            // Sütunları kəşf et
            var cols = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var c = new Npgsql.NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='employees'", conn))
            await using (var r = await c.ExecuteReaderAsync().ConfigureAwait(false))
                while (await r.ReadAsync().ConfigureAwait(false)) cols.Add(r.GetString(0));
            diag.Add($"employees sütunları ({cols.Count}): {string.Join(", ", cols)}");

            var nameCol = cols.Contains("full_name") ? "full_name"
                : cols.Contains("display_name") ? "display_name"
                : cols.Contains("name") ? "name"
                : cols.Contains("username") ? "username" : "id::text";
            var activeCol = cols.Contains("is_active") ? "e.is_active::text" : "NULL::text";
            var tenantCol = cols.Contains("tenant_id") ? "e.tenant_id::text" : "NULL::text";
            var hasPinCol = cols.Contains("pin_hash") ? "(e.pin_hash IS NOT NULL)::text" : "NULL::text";

            // ─────────────────────────────────────────────────────────────────────
            // DİAQNOSTİKA DÜZƏLİŞİ — bu dump «niyə login olmuram?» sualına cavab
            // VERMİRDİ və iki kor nöqtəsi vardı:
            //
            //  1) ROL həmişə «?» çıxırdı. Səbəb: rol sütunu `employees`-də AXTARILIRDI,
            //     halbuki orada belə sütun YOXDUR — rol `positions` cədvəlindədir.
            //     İndi login-in ÖZ ifadəsi (`PositionSchemaResolver`) və eyni
            //     `LEFT JOIN positions` istifadə olunur, yəni dump login-in gördüyünü
            //     göstərir, başqa bir şeyi yox.
            //
            //  2) PAROL sahəsi ümumiyyətlə göstərilmirdi, yalnız `pin_set`. Login isə
            //     `password_hash` ilə doğrulayır (`Argon2PasswordAuthenticator`), PIN
            //     yalnız kiosk yoludur. Yəni PIN-i olan, parolu OLMAYAN hesab dump-da
            //     tam sağlam görünürdü, login ekranında isə heç vaxt keçmirdi.
            // ─────────────────────────────────────────────────────────────────────
            var hasPasswordCol = cols.Contains("password_hash")
                ? "(e.password_hash IS NOT NULL AND length(trim(e.password_hash)) > 0)::text"
                : "NULL::text";

            string roleExpr;
            try
            {
                // Login ilə EYNİ mənbə — iki ayrı rol həlli məntiqi saxlamaq, dump-ın
                // login-dən fərqli cavab verməsi deməkdir.
                roleExpr = await KompasOS.Infrastructure.Database.PositionSchemaResolver
                    .GetRoleColumnExpressionAsync(conn).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                roleExpr = "NULL::text";
                diag.Add($"DİQQƏT: rol sütunu həll edilmədi ({ex.GetType().Name}: {ex.Message}) — " +
                         "login də eyni problemi yaşayacaq və hamını SELLER sayacaq.");
            }

            await using (var c = new Npgsql.NpgsqlCommand(
                $@"SELECT e.id, COALESCE(e.{nameCol}, e.id::text), {roleExpr}, {activeCol},
                          {tenantCol}, {hasPinCol}, {hasPasswordCol}
                     FROM kompasos.employees e
                     LEFT JOIN kompasos.positions p ON p.id = e.position_id
                    ORDER BY 2 LIMIT 100", conn))
            await using (var r = await c.ExecuteReaderAsync().ConfigureAwait(false))
            {
                var count = 0;
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    count++;
                    diag.Add(
                        $"  {count,3}. id={r.GetGuid(0)} | name={r.GetString(1)} " +
                        $"| role={(r.IsDBNull(2) ? "?" : r.GetString(2))} " +
                        $"| active={(r.IsDBNull(3) ? "?" : r.GetString(3))} " +
                        $"| tenant={(r.IsDBNull(4) ? "?" : r.GetString(4))} " +
                        $"| pin_set={(r.IsDBNull(5) ? "?" : r.GetString(5))} " +
                        $"| password_set={(r.IsDBNull(6) ? "?" : r.GetString(6))}");
                }
                diag.Add($"cəmi: {count}");
                diag.Add("QEYD: Login ekranı `password_set=True` tələb edir. `pin_set=True` " +
                         "yalnız kiosk PIN yoludur — parolsuz hesab login ekranından KEÇMİR " +
                         "(`--seed-password` ilə parol təyin edin).");
                diag.Add("QEYD: Login YALNIZ `tenant = config.TenantId` olan sətirləri görür — " +
                         "yuxarıdakı `config.TenantId` sətri ilə müqayisə edin.");
            }

            // Distinct tenant_id-lər (root seed üçün lazımdır)
            if (cols.Contains("tenant_id"))
            {
                await using var c = new Npgsql.NpgsqlCommand(
                    "SELECT DISTINCT tenant_id FROM kompasos.employees WHERE tenant_id IS NOT NULL LIMIT 10", conn);
                await using var r = await c.ExecuteReaderAsync().ConfigureAwait(false);
                var t = new System.Collections.Generic.List<string>();
                while (await r.ReadAsync().ConfigureAwait(false)) t.Add(r.GetGuid(0).ToString());
                diag.Add($"mövcud tenant_id-lər: {(t.Count == 0 ? "(yox — tenants cədvəlinə bax)" : string.Join(", ", t))}");

                // BUG FIX: `r` (yuxarıdakı oxucu) burada HƏLƏ AÇIQ idi və eyni bağlantıda
                // ikinci əmr işə salınırdı → `NpgsqlOperationInProgressException`, yəni
                // `tenants` sətirləri HEÇ VAXT göstərilmirdi (log-da «tenants oxunmadı»
                // yazılırdı və səbəb anlaşılmırdı). Oxucu indi əvvəlcə bağlanır.
                await r.DisposeAsync().ConfigureAwait(false);

                // tenants cədvəli `vendor` sxemindədir — `kompasos`-da DEYİL (əvvəlki versiya
                // burada 42P01 alırdı). `tenant_id` VƏ `id` AYRI sütunlardır — scope üçün
                // lazım olan `tenant_id`-dir, `id` sətrin öz açarıdır.
                try
                {
                    await using var c2 = new Npgsql.NpgsqlCommand(
                        Infrastructure.Database.SupabaseRootControlTenantDirectory.ListSql, conn);
                    await using var r2 = await c2.ExecuteReaderAsync().ConfigureAwait(false);
                    var tt = new System.Collections.Generic.List<string>();
                    while (await r2.ReadAsync().ConfigureAwait(false))
                        tt.Add($"{r2.GetGuid(0)} «{r2.GetString(1)}» ({r2.GetString(2)})");
                    diag.Add($"vendor.tenants sətirləri: {(tt.Count == 0 ? "(boş)" : string.Join(" | ", tt))}");
                }
                catch (Exception ex) { diag.Add($"tenants oxunmadı: {ex.GetType().Name}: {ex.Message}"); }
            }

            // `positions` sətirləri — rolun HANSI sütunda və HANSI formatda saxlandığını
            // göstərir. `PositionSchemaResolver` səhv sütun axtarsa hamı SELLER olur və
            // bu, ekranda «bölmələr açılmır» kimi görünür; log-da isə səbəb görünmürdü.
            try
            {
                var pcols = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await using (var pc = new Npgsql.NpgsqlCommand(
                    "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='positions'", conn))
                await using (var pr = await pc.ExecuteReaderAsync().ConfigureAwait(false))
                    while (await pr.ReadAsync().ConfigureAwait(false)) pcols.Add(pr.GetString(0));
                diag.Add($"positions sütunları ({pcols.Count}): {string.Join(", ", pcols)}");

                var codeCol = pcols.Contains("code") ? "code"
                    : pcols.Contains("role_code") ? "role_code"
                    : pcols.Contains("role") ? "role" : null;
                var titleCol = pcols.Contains("name_az") ? "name_az"
                    : pcols.Contains("title") ? "title"
                    : pcols.Contains("name") ? "name" : null;

                if (codeCol is null)
                {
                    diag.Add("positions: rol kodu sütunu TAPILMADI — hər kəs SELLER olacaq.");
                }
                else
                {
                    await using var pc2 = new Npgsql.NpgsqlCommand(
                        $"SELECT {codeCol}, {titleCol ?? "NULL::text"}, tenant_id::text, COUNT(*) OVER () " +
                        "FROM kompasos.positions ORDER BY 1 LIMIT 40", conn);
                    await using var pr2 = await pc2.ExecuteReaderAsync().ConfigureAwait(false);
                    var n = 0;
                    while (await pr2.ReadAsync().ConfigureAwait(false))
                    {
                        n++;
                        diag.Add($"  pos {n,3}. {codeCol}={(pr2.IsDBNull(0) ? "(null)" : pr2.GetString(0))} " +
                                 $"| ad={(pr2.IsDBNull(1) ? "(null)" : pr2.GetString(1))} " +
                                 $"| tenant={(pr2.IsDBNull(2) ? "(null)" : pr2.GetString(2))}");
                    }
                    diag.Add($"positions cəmi göstərilən: {n}");
                }
            }
            catch (Exception ex) { diag.Add($"positions oxunmadı: {ex.GetType().Name}: {ex.Message}"); }

            // ─────────────────────────────────────────────────────────────────────
            // İCAZƏ AÇARLARININ SƏTİR-SƏTİR UZLAŞMASI
            //
            // `PermissionCatalog` C# tərəfdəki 64 açarı saxlayır; runtime yoxlaması isə
            // `v_effective_permissions.flag_code = @k` şəklindədir. Bir açar bazada
            // FƏRQLİ yazılıbsa (və ya ümumiyyətlə yoxdursa) sorğu sadəcə BOŞ qayıdır —
            // yəni həmin icazə HEÇ VAXT verilmir, LAKİN heç bir xəta da görünmür.
            // Bu, ən çətin aşkarlanan səhv növüdür, ona görə diaqnostikada açıq sayılır.
            // ─────────────────────────────────────────────────────────────────────
            try
            {
                var dbCodes = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                await using (var fc = new Npgsql.NpgsqlCommand(
                    "SELECT code FROM kompasos.permission_flags", conn))
                await using (var fr = await fc.ExecuteReaderAsync().ConfigureAwait(false))
                    while (await fr.ReadAsync().ConfigureAwait(false)) dbCodes.Add(fr.GetString(0));

                var catalogKeys = new System.Collections.Generic.HashSet<string>(
                    Enum.GetValues<Core.Domain.Auth.Permission>()
                        .Select(Core.Domain.Auth.PermissionCatalog.DbKey),
                    StringComparer.Ordinal);

                var missingInDb = catalogKeys.Except(dbCodes).OrderBy(x => x, StringComparer.Ordinal).ToList();
                var extraInDb = dbCodes.Except(catalogKeys).OrderBy(x => x, StringComparer.Ordinal).ToList();

                diag.Add($"permission_flags: DB-də {dbCodes.Count}, kataloqda {catalogKeys.Count}.");
                diag.Add(missingInDb.Count == 0
                    ? "  ✓ Kataloqdakı hər açar DB-də var."
                    : $"  ✗ DB-də OLMAYAN kataloq açarları ({missingInDb.Count}) — bu icazələr HEÇ VAXT verilməyəcək: {string.Join(", ", missingInDb)}");
                diag.Add(extraInDb.Count == 0
                    ? "  ✓ DB-də artıq açar yoxdur."
                    : $"  ⚠ Kataloqda OLMAYAN DB açarları ({extraInDb.Count}) — kod onları oxumur: {string.Join(", ", extraInDb)}");
            }
            catch (Exception ex) { diag.Add($"permission_flags müqayisəsi alınmadı: {ex.GetType().Name}: {ex.Message}"); }
        }
        catch (Exception ex) { diag.Add($"XETA: {ex.GetType().Name}: {ex.Message}"); }
        finally { try { File.WriteAllLines(diagPath, diag); } catch { } }
    }

    /// <summary>
    /// `--seed-root` rejimi: env-dən oxuyub Root işçisini yaradır, mövcuddursa yeniləyir.
    /// PIN/parol CLI arqumenti kimi ötürülmür — proses siyahısına düşməsin.
    ///
    /// <para>
    /// <b>SXEM ETALONU İNDİ PAYLAŞILIR (qüsur düzəlişi).</b> Əvvəl bu rejim `employees`
    /// sütunlarını `information_schema`-dan kəşf edib rolu
    /// `role`/`role_code`/`system_role`/`position` sütunlarına yazmağa çalışırdı —
    /// CANLI SXEMDƏ BELƏ SÜTUN YOXDUR: rol `position_id` → `kompasos.positions.code`
    /// üzərindən gedir. Sütun tapılmayanda kod onu SÜKUTLA atlayırdı, yəni işçi ROLSUZ
    /// yaranırdı və nəticə iki yerdə görünürdü: açılışdakı ROOT/CEO sayğacı onu saymırdı
    /// (Setup Wizard bitməmiş sayılırdı), Kiosk rol həlli isə `COALESCE(..., 'SELLER')`
    /// ilə onu SATICI göstərirdi. İndi `--provision-tenant` ilə EYNİ SQL sabitləri və EYNİ
    /// <see cref="InsertEmployeeAsync"/> köməkçisi işlədilir — iki yol ayrıla bilmir.
    /// </para>
    ///
    /// <para>
    /// <b>PAROL DA YAZILA BİLİR (qüsur düzəlişi).</b> Login ekranı YALNIZ username+parol
    /// qəbul edir (`LoginView.xaml`; PIN yalnız «Şəxsi kabinet»in fasilə axını üçündür).
    /// Əvvəl yalnız `pin_hash` yazıldığı üçün yaradılan Root HEÇ BİR ekrandan daxil ola
    /// bilmirdi. `KOMPASOS_SEED_ROOT_PASSWORD` verilirsə `password_hash` da yazılır.
    /// </para>
    ///
    /// <para>
    /// <b>Env dəyişənləri:</b> `KOMPASOS_SEED_ROOT_PIN` (4 rəqəm, məcburi),
    /// `KOMPASOS_SEED_ROOT_FULLNAME` (məcburi), `KOMPASOS_SEED_ROOT_TENANT_ID` (məcburi),
    /// `KOMPASOS_SEED_ROOT_USERNAME` (opsional, defolt `root`),
    /// `KOMPASOS_SEED_ROOT_PASSWORD` (opsional — Login girişi üçün).
    /// </para>
    /// </summary>
    private static async System.Threading.Tasks.Task RunSeedRootMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "seed-root.log");
        var diag = new System.Collections.Generic.List<string> { $"[seed-root {DateTime.UtcNow:o}] başladı" };
        try
        {
            var pin = Environment.GetEnvironmentVariable("KOMPASOS_SEED_ROOT_PIN");
            var fullName = Environment.GetEnvironmentVariable("KOMPASOS_SEED_ROOT_FULLNAME");
            var tenantIdStr = Environment.GetEnvironmentVariable("KOMPASOS_SEED_ROOT_TENANT_ID");
            var password = Environment.GetEnvironmentVariable("KOMPASOS_SEED_ROOT_PASSWORD");

            // BUG FIX: əvvəl bu dəyişən YALNIZ mövcudluq yoxlamasında işlədilirdi, INSERT isə
            // username-i "root" kimi HARDCODE edirdi — yoxlama bir adı axtarır, yazı başqasını
            // yazırdı. Fərqli ad verən operator gözlədiyindən başqa sətir alırdı.
            var username = Environment.GetEnvironmentVariable("KOMPASOS_SEED_ROOT_USERNAME");
            if (string.IsNullOrWhiteSpace(username)) username = "root";
            username = username.Trim();

            if (string.IsNullOrWhiteSpace(pin) || pin.Length != 4 || !pin.All(char.IsDigit))
            { diag.Add("XETA: KOMPASOS_SEED_ROOT_PIN 4 rəqəm olmalıdır."); return; }
            if (string.IsNullOrWhiteSpace(fullName))
            { diag.Add("XETA: KOMPASOS_SEED_ROOT_FULLNAME lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(tenantIdStr) || !Guid.TryParse(tenantIdStr, out var tenantId))
            { diag.Add("XETA: KOMPASOS_SEED_ROOT_TENANT_ID düzgün UUID olmalıdır."); return; }
            if (password is not null && password.Length < 8)
            { diag.Add("XETA: KOMPASOS_SEED_ROOT_PASSWORD ən azı 8 simvol olmalıdır."); return; }

            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) { diag.Add("XETA: config yoxdur."); return; }

            var pepper = cfg.HashPepper ?? string.Empty;
            if (pepper.Length == 0)
                diag.Add("XƏBƏRDARLIQ: HashPepper boşdur — əvvəlcə `--onboard-config` işlədin. " +
                         "Əks halda PIN yoxlaması açılışda fail edir (SEC-005) və bu PIN işə yaramır.");

            string Hash(string secret) => Isopoh.Cryptography.Argon2.Argon2.Hash(
                secret + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);

            var pinHash = Hash(pin!);
            var passwordHash = password is null ? null : Hash(password);
            diag.Add($"pin_hash yaradıldı (Argon2id, pepper_len={pepper.Length}).");
            if (passwordHash is null)
                diag.Add("QEYD: parol verilmədi → bu Root LOGIN EKRANINDAN daxil OLA BİLMƏYƏCƏK " +
                         "(Login yalnız username+parol qəbul edir; PIN fasilə/Kiosk üçündür). " +
                         "Login lazımdırsa KOMPASOS_SEED_ROOT_PASSWORD verin.");

            var connStr = Infrastructure.Database.DsnConverter.ToNpgsql(cfg.PostgresDsn!);
            await using var conn = new Npgsql.NpgsqlConnection(connStr);
            await conn.OpenAsync().ConfigureAwait(false);
            await using var tx = await conn.BeginTransactionAsync().ConfigureAwait(false);

            // Rol `positions.code = 'ROOT'`-dan gəlir. Tapılmasa DAYANIRIQ — rolsuz işçi
            // yaratmaq məhz düzəldilən qüsurun özüdür (sükutla SATICI kimi görünürdü).
            Guid rootPositionId;
            await using (var pCmd = new Npgsql.NpgsqlCommand(
                Infrastructure.Database.TenantProvisioningSql.SelectPositionIdByCodeSql, conn, tx))
            {
                pCmd.Parameters.Add("@code", NpgsqlTypes.NpgsqlDbType.Text).Value = "ROOT";
                pCmd.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId;
                if (await pCmd.ExecuteScalarAsync().ConfigureAwait(false) is not Guid pid)
                {
                    diag.Add("XETA: `kompasos.positions`-də code='ROOT' sətri tapılmadı — positions " +
                             "seed-i tətbiq olunmayıb. ROLSUZ işçi YARADILMIR (fail-closed).");
                    return;
                }
                rootPositionId = pid;
            }
            diag.Add($"ROOT position_id = {rootPositionId}");

            // UPSERT. `position_id` DƏ yenilənir — köhnə, qüsurlu rejimlə ROLSUZ yaradılmış
            // mövcud sətirlər bu çağırışla özbaşına düzəlsin deyə.
            await using (var chk = new Npgsql.NpgsqlCommand(
                "SELECT id FROM kompasos.employees WHERE LOWER(username) = LOWER(@u) AND tenant_id = @t", conn, tx))
            {
                chk.Parameters.Add("@u", NpgsqlTypes.NpgsqlDbType.Text).Value = username;
                chk.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId;
                if (await chk.ExecuteScalarAsync().ConfigureAwait(false) is Guid existingId)
                {
                    await using var upd = new Npgsql.NpgsqlCommand(
                        "UPDATE kompasos.employees SET " +
                        " pin_hash = @h, position_id = @pos, " +
                        // COALESCE: parol verilməyibsə MÖVCUD parol qorunur — `NULL` yazsaydıq
                        // sadəcə PIN yeniləmək işləyən Login-i sükutla söndürərdi.
                        " password_hash = COALESCE(@pw, password_hash), " +
                        " pin_failed_attempts = 0, pin_locked_until = NULL, " +
                        " is_active = TRUE, updated_at = NOW() " +
                        "WHERE id = @id", conn, tx);
                    upd.Parameters.Add("@h", NpgsqlTypes.NpgsqlDbType.Text).Value = pinHash;
                    upd.Parameters.Add("@pos", NpgsqlTypes.NpgsqlDbType.Uuid).Value = rootPositionId;
                    upd.Parameters.Add("@pw", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)passwordHash ?? DBNull.Value;
                    upd.Parameters.Add("@id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = existingId;
                    var uprows = await upd.ExecuteNonQueryAsync().ConfigureAwait(false);
                    await tx.CommitAsync().ConfigureAwait(false);
                    diag.Add($"UPDATE: mövcud '{username}' (id={existingId}) yeniləndi ({uprows} sətir) — " +
                             $"PIN + position_id{(passwordHash is null ? "" : " + parol")}.");
                    return;
                }
            }

            var (firstName, lastName) = Infrastructure.Database.TenantProvisioningSql.SplitFullName(fullName);
            // `store_id` NULL — Root bütün şəbəkəyə baxır (CEO ilə eyni qərar).
            var newId = await InsertEmployeeAsync(conn, tx, tenantId, rootPositionId, storeId: null,
                firstName, lastName, username, passwordHash, pinHash, notificationEmail: null, "ROOT", diag);
            await tx.CommitAsync().ConfigureAwait(false);
            diag.Add($"UĞUR: Root yaradıldı — id={newId}, username='{username}', ad='{fullName}'.");
        }
        catch (Exception ex) { diag.Add($"XETA: {ex.GetType().Name}: {ex.Message}"); }
        finally { try { File.WriteAllLines(diagPath, diag); } catch { } }
    }

    /// <summary>
    /// `--seed-password` rejimi: mövcud işçinin `password_hash` sütununu Argon2id + pepper
    /// ilə UPDATE edir. Login (username+parol) test etmək üçün. `must_change_password`
    /// avtomatik `false`-a düşür (test axını üçün).
    /// </summary>
    private static async System.Threading.Tasks.Task RunSeedPasswordMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "seed-password.log");
        var diag = new System.Collections.Generic.List<string> { $"[seed-password {DateTime.UtcNow:o}] başladı" };
        try
        {
            var username = Environment.GetEnvironmentVariable("KOMPASOS_SEED_PASSWORD_USERNAME");
            var password = Environment.GetEnvironmentVariable("KOMPASOS_SEED_PASSWORD");
            var tenantRaw = Environment.GetEnvironmentVariable("KOMPASOS_SEED_PASSWORD_TENANT_ID");

            if (string.IsNullOrWhiteSpace(username)) { diag.Add("XETA: KOMPASOS_SEED_PASSWORD_USERNAME lazımdır."); return; }
            if (string.IsNullOrEmpty(password) || password.Length < 4) { diag.Add("XETA: KOMPASOS_SEED_PASSWORD ən azı 4 simvol olmalıdır."); return; }

            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) { diag.Add("XETA: config yoxdur."); return; }

            var pepper = cfg.HashPepper ?? string.Empty;
            var hash = Isopoh.Cryptography.Argon2.Argon2.Hash(
                password + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);
            diag.Add($"password_hash yaradıldı (Argon2id, pepper_len={pepper.Length}).");

            var connStr = Infrastructure.Database.DsnConverter.ToNpgsql(cfg.PostgresDsn!);
            await using var conn = new Npgsql.NpgsqlConnection(connStr);
            await conn.OpenAsync().ConfigureAwait(false);

            Guid? tenantId = null;
            if (!string.IsNullOrWhiteSpace(tenantRaw) && Guid.TryParse(tenantRaw, out var t)) tenantId = t;

            await using var cmd = new Npgsql.NpgsqlCommand(
                "UPDATE kompasos.employees " +
                "SET password_hash=@h, must_change_password=FALSE, updated_at=NOW() " +
                "WHERE LOWER(username)=LOWER(@u) " +
                "AND (@t::uuid IS NULL OR tenant_id=@t) " +
                "AND is_active=TRUE", conn);
            cmd.Parameters.Add("@h", NpgsqlTypes.NpgsqlDbType.Text).Value = hash;
            cmd.Parameters.Add("@u", NpgsqlTypes.NpgsqlDbType.Text).Value = username;
            cmd.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId is Guid tt ? tt : (object)DBNull.Value;

            var rows = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            if (rows == 0) diag.Add($"XƏBƏRDARLIQ: '{username}' username-li aktiv işçi tapılmadı — heç bir sətir yenilənmədi.");
            else diag.Add($"UĞUR: '{username}' üçün password_hash yeniləndi ({rows} sətir).");
        }
        catch (Exception ex) { diag.Add($"XETA: {ex.GetType().Name}: {ex.Message}"); }
        finally { try { File.WriteAllLines(diagPath, diag); } catch { } }
    }

    /// <summary>
    /// `--provision-tenant` rejimi: vendor multi-tenant workflow. Bir atomic
    /// tranzaksiyada YARADIR: lisenziya lövbəri + vendor reyestri + store + CEO + (opsional) Root.
    /// Wizard-ı bypass edir — vendor operator PC-də bir neçə müştəri şirkəti
    /// idarə etmək üçün. Env kontraktı üçün bax `App.xaml.cs`-də args check bloku.
    /// Nəticə `provision-tenant.result` faylına KEY=VALUE formatında yazılır.
    ///
    /// <para>
    /// <b>Sxem qeydi:</b> tenant reyestri <c>vendor.tenants</c>-dır — <c>kompasos.tenants</c>
    /// MÖVCUD DEYİL (əvvəlki versiya oraya INSERT edib <c>42P01</c> ilə dayanırdı). Sütun
    /// adları <c>schema-snapshot.json</c>-dan götürülüb və
    /// <see cref="Infrastructure.Database.TenantProvisioningSql"/>-də sabitdir; əvvəlki
    /// «sütun varsa əlavə et» adaptiv qurma çıxarılıb, çünki səhv ad sükutla atlanır və
    /// NOT NULL sütun INSERT-dən düşəndə səbəbi anlaşılmayan <c>23502</c> verirdi.
    /// </para>
    /// </summary>
    private static async System.Threading.Tasks.Task RunProvisionTenantMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "provision-tenant.log");
        var diag = new System.Collections.Generic.List<string> { $"[provision-tenant {DateTime.UtcNow:o}] başladı" };
        var status = "FAILED";
        Guid? tenantId = null, storeId = null, ceoId = null, rootId = null;
        var licenseKey = "n/a";
        try
        {
            // ─── Env oxu + validation ────────────────────────────────────────
            string? Env(string k) => Environment.GetEnvironmentVariable(k);
            var company = Env("KOMPASOS_PROVISION_COMPANY_NAME");
            var storeCode = Env("KOMPASOS_PROVISION_STORE_CODE");
            var storeName = Env("KOMPASOS_PROVISION_STORE_NAME");
            var storeBrand = Env("KOMPASOS_PROVISION_STORE_BRAND");
            var storeAddress = Env("KOMPASOS_PROVISION_STORE_ADDRESS") ?? string.Empty;
            var ceoFullName = Env("KOMPASOS_PROVISION_CEO_FULLNAME");
            var ceoUsername = Env("KOMPASOS_PROVISION_CEO_USERNAME");
            var ceoPassword = Env("KOMPASOS_PROVISION_CEO_PASSWORD");
            var ceoEmail = Env("KOMPASOS_PROVISION_CEO_EMAIL");
            var contactEmail = Env("KOMPASOS_PROVISION_CONTACT_EMAIL");
            var licenseKeyEnv = Env("KOMPASOS_PROVISION_LICENSE_KEY");
            var rootPin = Env("KOMPASOS_PROVISION_ROOT_PIN");
            var rootFullName = Env("KOMPASOS_PROVISION_ROOT_FULLNAME");
            var rootPassword = Env("KOMPASOS_PROVISION_ROOT_PASSWORD");

            void Fail(string msg) { diag.Add("XETA: " + msg); Console.Error.WriteLine("ERROR: " + msg); }
            if (string.IsNullOrWhiteSpace(company)) { Fail("KOMPASOS_PROVISION_COMPANY_NAME lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(storeCode)) { Fail("KOMPASOS_PROVISION_STORE_CODE lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(storeName)) { Fail("KOMPASOS_PROVISION_STORE_NAME lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(storeBrand)) { Fail("KOMPASOS_PROVISION_STORE_BRAND lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(ceoFullName)) { Fail("KOMPASOS_PROVISION_CEO_FULLNAME lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(ceoUsername)) { Fail("KOMPASOS_PROVISION_CEO_USERNAME lazımdır."); return; }
            if (string.IsNullOrWhiteSpace(ceoPassword) || ceoPassword!.Length < 8) { Fail("KOMPASOS_PROVISION_CEO_PASSWORD ən azı 8 simvol."); return; }

            // `chk_employee_username` DB CHECK-i: ^[a-z0-9][a-z0-9._-]{2,31}$. Burada
            // yoxlamasaq tranzaksiyanın ORTASINDA `23514` alardıq və operator səbəbi görməzdi.
            if (!Infrastructure.Database.TenantProvisioningSql.IsValidUsername(ceoUsername))
            { Fail($"KOMPASOS_PROVISION_CEO_USERNAME formatı yanlışdır ('{ceoUsername}') — 3-32 simvol, hərf/rəqəmlə başlamalı, yalnız a-z 0-9 . _ - ."); return; }

            // `kompasos.license_tenants.company_contact_email` NOT NULL-dur və e-poçt
            // CHECK-i var — ona görə əlaqə e-poçtu MƏCBURİDİR (CEO e-poçtuna düşür).
            if (string.IsNullOrWhiteSpace(contactEmail)) contactEmail = ceoEmail;
            if (!Infrastructure.Database.TenantProvisioningSql.IsValidEmail(contactEmail))
            { Fail("KOMPASOS_PROVISION_CONTACT_EMAIL (və ya CEO_EMAIL) düzgün e-poçt olmalıdır — lisenziya sətri onsuz yaradıla bilmir."); return; }

            // Boş və ya formatı pozuq CEO e-poçtu `chk_employee_notification_email`-i pozardı —
            // belə halda sütun NULL qalır (nullable), amma logda görünür.
            if (!string.IsNullOrWhiteSpace(ceoEmail) && !Infrastructure.Database.TenantProvisioningSql.IsValidEmail(ceoEmail))
            { diag.Add($"XƏBƏRDARLIQ: CEO e-poçtu ('{ceoEmail}') formatı yanlışdır — notification_email NULL yazılacaq."); ceoEmail = null; }

            var makeRoot = !string.IsNullOrWhiteSpace(rootPin);
            if (makeRoot)
            {
                if (rootPin!.Length != 4 || !rootPin.All(char.IsDigit)) { Fail("KOMPASOS_PROVISION_ROOT_PIN 4 rəqəm olmalıdır."); return; }
                if (string.IsNullOrWhiteSpace(rootFullName)) { Fail("KOMPASOS_PROVISION_ROOT_FULLNAME lazımdır (Root PIN verilibsə)."); return; }
                if (!string.IsNullOrEmpty(rootPassword) && rootPassword.Length < 8) { Fail("KOMPASOS_PROVISION_ROOT_PASSWORD ən azı 8 simvol olmalıdır."); return; }
            }

            // Lisenziya açarı: operator əvvəlcədən verə bilər (mövcud müqavilə açarı);
            // verməyibsə yaradılır və `provision-tenant.result`-a AÇIQ yazılır ki, itməsin.
            licenseKey = string.IsNullOrWhiteSpace(licenseKeyEnv)
                ? Infrastructure.Database.TenantProvisioningSql.GenerateLicenseKey()
                : licenseKeyEnv!.Trim();
            diag.Add($"lisenziya açarı: {(string.IsNullOrWhiteSpace(licenseKeyEnv) ? "yaradıldı" : "env-dən götürüldü")}.");

            // ─── Config + connection ─────────────────────────────────────────
            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) { Fail("config yoxdur — əvvəlcə --onboard-config işlədin."); return; }

            var pepper = cfg.HashPepper ?? string.Empty;
            var ceoPwHash = Isopoh.Cryptography.Argon2.Argon2.Hash(
                ceoPassword + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);
            string? rootPinHash = makeRoot
                ? Isopoh.Cryptography.Argon2.Argon2.Hash(
                    rootPin + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                    type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing)
                : null;

            // BUG FIX: Root əvvəl YALNIZ `pin_hash` ilə yaradılırdı. DB `chk_employee_auth`
            // şərtini ödəyirdi, LAKİN Login ekranı yalnız username+PAROL qəbul edir
            // (`LoginView.xaml`; PIN yalnız «Şəxsi kabinet»in fasilə axını üçündür) — yəni provisioning
            // uğurla bitirdi, sonra Root heç bir ekrandan daxil ola bilmirdi.
            string? rootPwHash = makeRoot && !string.IsNullOrEmpty(rootPassword)
                ? Isopoh.Cryptography.Argon2.Argon2.Hash(
                    rootPassword + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                    type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing)
                : null;
            if (makeRoot && rootPwHash is null)
                diag.Add("QEYD: KOMPASOS_PROVISION_ROOT_PASSWORD verilmədi → Root Login ekranından " +
                         "daxil OLA BİLMƏYƏCƏK (yalnız PIN yolları: fasilə modalı, Kiosk).");

            diag.Add($"hash-lər hazırlandı (Argon2id, pepper_len={pepper.Length}, makeRoot={makeRoot}, " +
                     $"rootParol={(rootPwHash is null ? "yox" : "var")}).");

            var connStr = Infrastructure.Database.DsnConverter.ToNpgsql(cfg.PostgresDsn!);
            await using var conn = new Npgsql.NpgsqlConnection(connStr);
            await conn.OpenAsync().ConfigureAwait(false);

            // ─── Lövbər cədvəlini KATALOQDAN oxu (təxmin etmə) ───────────────
            // `stores.tenant_id` / `employees.tenant_id` FK-ları hansı cədvələ baxır?
            // Onu yaratmadan store/employee INSERT-i `23503` ilə düşərdi.
            async System.Threading.Tasks.Task<string?> TenantFkTargetAsync(string table)
            {
                await using var c = new Npgsql.NpgsqlCommand(
                    Infrastructure.Database.TenantProvisioningSql.SelectTenantFkTargetSql, conn);
                c.Parameters.Add("@table", NpgsqlTypes.NpgsqlDbType.Text).Value = table;
                var v = await c.ExecuteScalarAsync().ConfigureAwait(false);
                return v as string;
            }

            var empAnchor = await TenantFkTargetAsync("kompasos.employees").ConfigureAwait(false);
            var storeAnchor = await TenantFkTargetAsync("kompasos.stores").ConfigureAwait(false);
            diag.Add($"tenant_id FK hədəfi: employees→{empAnchor ?? "(FK yoxdur)"}, stores→{storeAnchor ?? "(FK yoxdur)"}");

            var anchorTable = Infrastructure.Database.TenantProvisioningSql.TenantAnchorTable;
            // HƏR İKİ FK gözlənilən lövbərə baxmalıdır. Biri fərqli cədvələ baxsaydı və biz
            // sükutla davam etsəydik, INSERT `23503` ilə düşər, səbəb isə logda görünməzdi.
            foreach (var (table, target) in new[] { ("employees", empAnchor), ("stores", storeAnchor) })
            {
                if (target is not null && !string.Equals(target, anchorTable, StringComparison.OrdinalIgnoreCase))
                {
                    Fail($"kompasos.{table}.tenant_id FK gözlənilməyən cədvələ baxır: {target} " +
                         $"(gözlənilirdi {anchorTable}). Sxem dəyişib — provisioning kodu yenilənməlidir.");
                    return;
                }
            }
            var needAnchorRow = empAnchor is not null || storeAnchor is not null;

            // ─── Tranzaksiya: hamısı və ya heç biri ──────────────────────────
            await using var tx = await conn.BeginTransactionAsync().ConfigureAwait(false);

            tenantId = Guid.NewGuid();
            var vendorRowId = Guid.NewGuid();   // vendor.tenants.id (PK) — tenant_id-dən AYRIDIR

            // 1) Lisenziya lövbəri. Per-tenant `positions` seed-i buna bağlıdır
            //    (bax FirstRunSetupUseCase §«TENANT SƏTRİ ROLLARDAN ƏVVƏL»), ona görə
            //    position axtarışından ƏVVƏL yazılır.
            if (needAnchorRow)
            {
                await using var aCmd = new Npgsql.NpgsqlCommand(
                    Infrastructure.Database.TenantProvisioningSql.InsertLicenseTenantSql, conn, tx);
                aCmd.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId.Value;
                aCmd.Parameters.Add("@tenant_name", NpgsqlTypes.NpgsqlDbType.Text).Value = company!;
                aCmd.Parameters.Add("@license_key_hash", NpgsqlTypes.NpgsqlDbType.Text).Value =
                    Infrastructure.Database.TenantProvisioningSql.HashLicenseKey(licenseKey);
                aCmd.Parameters.Add("@contact_email", NpgsqlTypes.NpgsqlDbType.Text).Value = contactEmail!;
                await aCmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                diag.Add($"{anchorTable} lövbəri yaradıldı: tenant_id={tenantId}");
            }

            // 2) Vendor reyestri — `vendor.tenants` (status defolta: 'ODENIS_GOZLENILIR').
            await using (var tCmd = new Npgsql.NpgsqlCommand(
                Infrastructure.Database.TenantProvisioningSql.InsertVendorTenantSql, conn, tx))
            {
                tCmd.Parameters.Add("@id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = vendorRowId;
                tCmd.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId.Value;
                tCmd.Parameters.Add("@company_name", NpgsqlTypes.NpgsqlDbType.Text).Value = company!;
                tCmd.Parameters.Add("@license_key", NpgsqlTypes.NpgsqlDbType.Text).Value = licenseKey;
                tCmd.Parameters.Add("@contact_email", NpgsqlTypes.NpgsqlDbType.Text).Value = contactEmail!;
                await tCmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            diag.Add($"vendor.tenants yaradıldı: id={vendorRowId} tenant_id={tenantId} company_name='{company}'");

            // 3) Rol sətirləri — sxemdə rol `employees.role` DEYİL, `positions.code` üzərindədir.
            async System.Threading.Tasks.Task<Guid?> PositionIdAsync(string code)
            {
                await using var c = new Npgsql.NpgsqlCommand(
                    Infrastructure.Database.TenantProvisioningSql.SelectPositionIdByCodeSql, conn, tx);
                c.Parameters.Add("@code", NpgsqlTypes.NpgsqlDbType.Text).Value = code;
                c.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId!.Value;
                var v = await c.ExecuteScalarAsync().ConfigureAwait(false);
                return v is Guid g ? g : (Guid?)null;
            }

            var ceoPositionId = await PositionIdAsync("CEO").ConfigureAwait(false);
            if (ceoPositionId is null)
            { Fail("kompasos.positions-da 'CEO' kodu tapılmadı (nə tenant-ə məxsus, nə qlobal) — rol seed-i yoxdur."); return; }
            Guid? rootPositionId = null;
            if (makeRoot)
            {
                rootPositionId = await PositionIdAsync("ROOT").ConfigureAwait(false);
                if (rootPositionId is null)
                { Fail("kompasos.positions-da 'ROOT' kodu tapılmadı — Root hesabı yaradıla bilmir."); return; }
            }
            diag.Add($"position_id-lər: CEO={ceoPositionId}, ROOT={(rootPositionId?.ToString() ?? "n/a")}");

            // 4) stores INSERT
            storeId = Guid.NewGuid();
            await using (var sCmd = new Npgsql.NpgsqlCommand(
                Infrastructure.Database.TenantProvisioningSql.InsertStoreSql, conn, tx))
            {
                sCmd.Parameters.Add("@id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = storeId.Value;
                sCmd.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId.Value;
                sCmd.Parameters.Add("@code", NpgsqlTypes.NpgsqlDbType.Text).Value = storeCode!;
                sCmd.Parameters.Add("@name", NpgsqlTypes.NpgsqlDbType.Text).Value = storeName!;
                sCmd.Parameters.Add("@brand", NpgsqlTypes.NpgsqlDbType.Text).Value = storeBrand!;
                sCmd.Parameters.Add("@address", NpgsqlTypes.NpgsqlDbType.Text).Value = storeAddress;
                await sCmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            diag.Add($"store yaradıldı: id={storeId} code='{storeCode}' name='{storeName}'");

            // 5) CEO INSERT. `store_id` NULL — CEO bütün şəbəkəyə baxır; bir mağazaya
            //    bağlansaydı hesabatlar sükutla məhdudlaşardı (FirstRunSetupUseCase ilə eyni qərar).
            var (ceoFirst, ceoLast) = Infrastructure.Database.TenantProvisioningSql.SplitFullName(ceoFullName);
            ceoId = await InsertEmployeeAsync(conn, tx, tenantId.Value, ceoPositionId.Value, null,
                ceoFirst, ceoLast, ceoUsername!, ceoPwHash, null, ceoEmail, "CEO", diag);

            // 6) (opsional) Root INSERT — parolsuz, yalnız PIN (`chk_employee_auth` ödənir).
            if (makeRoot)
            {
                var (rootFirst, rootLast) = Infrastructure.Database.TenantProvisioningSql.SplitFullName(rootFullName);
                rootId = await InsertEmployeeAsync(conn, tx, tenantId.Value, rootPositionId!.Value, null,
                    rootFirst, rootLast, "root", rootPwHash, rootPinHash, null, "ROOT", diag);
            }

            await tx.CommitAsync().ConfigureAwait(false);
            status = "OK";
            diag.Add("COMMIT — provisioning uğurludur.");
        }
        catch (Exception ex)
        {
            diag.Add($"XETA: {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // DİQQƏT: bu WinExe-dir (WPF) — konsol bağlanmayıb, ona görə `Console.Out`
            // çağıran PowerShell prosesi tərəfindən TUTULMUR. Nəticə struktur fayla yazılır;
            // `provision-tenant.ps1` onu oxuyur. (`--seed-root` da eyni səbəbdən log faylı
            // istifadə edir.)
            var resultPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "provision-tenant.result");
            try
            {
                File.WriteAllLines(resultPath, new[]
                {
                    "TENANT_ID=" + (tenantId?.ToString() ?? "n/a"),
                    "STORE_ID="  + (storeId?.ToString()  ?? "n/a"),
                    "CEO_ID="    + (ceoId?.ToString()    ?? "n/a"),
                    "ROOT_ID="   + (rootId?.ToString()   ?? "n/a"),
                    // Açar YALNIZ uğurda göstərilir — uğursuzluqda DB-də sətir yoxdur,
                    // yəni yazılmamış açarı operatora vermək yanlış olardı.
                    "LICENSE_KEY=" + (status == "OK" ? licenseKey : "n/a"),
                    "STATUS="    + status,
                });
            }
            catch (Exception ioEx) { diag.Add($"XETA(result yazısı): {ioEx.Message}"); }
            try { File.WriteAllLines(diagPath, diag); } catch { }
        }
    }

    /// <summary>
    /// `--provision-tenant` üçün işçi INSERT-i. Sabit formalıdır — sütun adları
    /// <see cref="Infrastructure.Database.TenantProvisioningSql.InsertEmployeeSql"/>-də
    /// snapshot-a görə kilidlənib.
    /// <para>
    /// Əvvəlki adaptiv variant <c>full_name</c>/<c>role</c>/<c>position</c>/<c>email</c>
    /// axtarırdı — SXEMDƏ BELƏ SÜTUNLAR YOXDUR (ad <c>first_name</c>+<c>last_name</c>,
    /// rol <c>position_id</c>, e-poçt <c>notification_email</c>). Sütun tapılmadıqda
    /// sükutla atlandığı üçün NOT NULL <c>first_name</c>/<c>last_name</c>/<c>position_id</c>
    /// INSERT-dən düşürdü və <c>23502</c> alınırdı.
    /// </para>
    /// <c>roleLabel</c> yalnız log üçündür — rol DB-də <c>position_id</c> ilə təyin olunur.
    /// </summary>
    private static async System.Threading.Tasks.Task<Guid> InsertEmployeeAsync(
        Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx,
        Guid tenantId, Guid positionId, Guid? storeId,
        string firstName, string lastName, string username,
        string? passwordHash, string? pinHash, string? notificationEmail,
        string roleLabel,
        System.Collections.Generic.List<string> diag)
    {
        var id = Guid.NewGuid();
        await using var cmd = new Npgsql.NpgsqlCommand(
            Infrastructure.Database.TenantProvisioningSql.InsertEmployeeSql, conn, tx);

        cmd.Parameters.Add("@id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@position_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = positionId;
        cmd.Parameters.Add("@store_id", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@first_name", NpgsqlTypes.NpgsqlDbType.Text).Value = firstName;
        cmd.Parameters.Add("@last_name", NpgsqlTypes.NpgsqlDbType.Text).Value = lastName;
        cmd.Parameters.Add("@username", NpgsqlTypes.NpgsqlDbType.Text).Value = username;
        cmd.Parameters.Add("@notification_email", NpgsqlTypes.NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(notificationEmail) ? DBNull.Value : notificationEmail;
        cmd.Parameters.Add("@password_hash", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)passwordHash ?? DBNull.Value;
        cmd.Parameters.Add("@pin_hash", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)pinHash ?? DBNull.Value;
        // İlk hesabı operator özü təyin edir — məcburi dəyişmə tələb olunmur.
        cmd.Parameters.Add("@must_change_password", NpgsqlTypes.NpgsqlDbType.Boolean).Value = false;

        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        diag.Add($"{roleLabel} yaradıldı: id={id} username='{username}' ad='{firstName} {lastName}' position_id={positionId}");
        return id;
    }

    private static async System.Threading.Tasks.Task<string?> ReadScalarAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        var r = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
        return r?.ToString();
    }

    private static async System.Threading.Tasks.Task<System.Collections.Generic.List<string>> ReadListAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        var list = new System.Collections.Generic.List<string>();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        while (await r.ReadAsync().ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }

    private static async System.Threading.Tasks.Task<System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>> ReadDictListAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        var list = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        while (await r.ReadAsync().ConfigureAwait(false))
        {
            var row = new System.Collections.Generic.Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++)
            {
                var name = r.GetName(i);
                var val = r.IsDBNull(i) ? null : r.GetValue(i);
                // Serializable-a çevir
                row[name] = val switch
                {
                    Guid g => g.ToString(),
                    DateTime dt => dt.ToString("o"),
                    DateTimeOffset dto => dto.ToString("o"),
                    _ => val
                };
            }
            list.Add(row);
        }
        return list;
    }

    /// <summary>
    /// Başlıqdakı zəng düyməsini SAXLANILMIŞ bildirişlərə bağlayır.
    ///
    /// <para>
    /// <b>Niyə burada, <c>AppHeader</c>-in içində deyil:</b> <c>AppHeader</c> saf görünüş
    /// komponentidir və nə <c>INotificationInbox</c>-u, nə də sessiya aktorunu tanıyır.
    /// Bağlantı kompozisiya kökündə qurulur — komponent Shell-dən kənarda da işlək qalır.
    /// </para>
    ///
    /// <para>
    /// <b>Siyahı hər açılışda YENİDƏN oxunur</b> (deleqat, hazır siyahı deyil): istifadəçi
    /// məhz yeni bildiriş gözlədiyi üçün zəngə basır; keşlənmiş siyahı «bildiriş yoxdur»
    /// yazarkən qutuda əslində bildiriş olardı.
    /// </para>
    ///
    /// <para>
    /// Autentifikasiya olunmayıb və ya Root (cross-tenant) sessiyadırsa BOŞ siyahı qaytarılır:
    /// bildirişlər bir şirkətin sənədidir, Root scope ilə sorğu qadağandır.
    /// </para>
    /// </summary>
    private void WireNotificationInbox(MainWindow main)
    {
        var header = main.FindName("AppHeader") as KompasOS.UI.Controls.HaulixShell.AppHeader;
        if (header is null)
        {
            _logger?.LogWarning("AppHeader tapılmadı — bildiriş qutusu bağlanmadı.");
            return;
        }

        var actor = _host!.Services.GetRequiredService<ICurrentActorContext>();
        var inbox = _host.Services.GetRequiredService<KompasOS.Core.Interfaces.INotificationInbox>();

        header.NotificationSource = async ct =>
        {
            if (!actor.IsAuthenticated) return System.Array.Empty<object>();

            var scope = actor.CurrentScope;
            if (scope.IsRoot) return System.Array.Empty<object>();

            var rows = await inbox.ListRecentAsync(scope, actor.ActorId, NotificationInboxLimit, ct)
                .ConfigureAwait(false);
            return rows.Cast<object>().ToList();
        };

        // Açılan qutu = oxunmuş şəxsi bildirişlər. Sayğac dərhal sıfırlanır.
        header.InboxShown = async ct =>
        {
            if (!actor.IsAuthenticated || actor.CurrentScope.IsRoot) return;
            try
            {
                await inbox.MarkPersonalAsReadAsync(actor.CurrentScope, actor.ActorId, ct).ConfigureAwait(true);
                header.UnreadCount = 0;
            }
            catch (Exception ex)
            {
                // Oxundu işarəsi yazılmadısa sayğac olduğu kimi qalır — növbəti açılışda yenə cəhd.
                _logger?.LogWarning(ex, "NOTIFICATION_MARK_READ_FAILED");
            }
        };

        // SƏS (2026-09-27, sahib: «notifications-a səs də əlavə et»). Yeni oxunmamış bildiriş
        // gələndə Windows-un bildiriş səsi — Root açarı `NOTIFICATION_SOUND_ENABLED` ilə söndürülür.
        var sound = _host.Services.GetService<KompasOS.UI.Services.INotificationSoundPlayer>();
        var limits = _host.Services.GetService<KompasOS.Core.Domain.Policies.ISystemLimits>();
        var detector = new KompasOS.UI.Services.NewNotificationDetector();

        async Task PlaySoundIfEnabledAsync()
        {
            if (sound is null) return;
            var enabled = true;
            if (limits is not null)
            {
                try
                {
                    enabled = await limits.GetBoolAsync(actor.CurrentScope,
                        KompasOS.Core.Domain.Policies.SystemLimitKey.NotificationSoundEnabled).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    // Açar oxunmasa defolt (açıq) qalır — səs əlavədir, sükut isə bildirişi gizlədərdi.
                    _logger?.LogDebug(ex, "NOTIFICATION_SOUND_FLAG_READ_FAILED");
                }
            }
            if (enabled) sound.PlayNewNotification();
        }

        // SAYĞAC. Əvvəl XAML-də sabit `0` idi — bildiriş gəlsə də zəngdə heç nə görünmürdü.
        // Hər dəqiqə bir sorğu: sessiya yoxlaması ilə eyni tempdə (pooler limitinə yük
        // gətirməsin), girişdə isə dərhal.
        async Task RefreshBadgeAsync()
        {
            try
            {
                if (!actor.IsAuthenticated || actor.CurrentScope.IsRoot)
                {
                    header.UnreadCount = 0;
                    detector.Reset();
                    return;
                }
                var rows = await inbox.ListRecentAsync(actor.CurrentScope, actor.ActorId, NotificationInboxLimit)
                    .ConfigureAwait(true);
                header.UnreadCount = rows.Count(r => r.IsUnread && !r.IsBroadcast);
                if (detector.Observe(rows)) await PlaySoundIfEnabledAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // Sayğac bəzəkdir — oxunmasa proqram işləməyə davam edir, səbəb jurnaldadır.
                _logger?.LogDebug(ex, "NOTIFICATION_BADGE_REFRESH_FAILED");
            }
        }

        var badgeTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, main.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(NotificationBadgePollSeconds),
        };
        badgeTimer.Tick += async (_, _) => await RefreshBadgeAsync().ConfigureAwait(true);
        badgeTimer.Start();
        actor.AuthChanged += (_, _) =>
            main.Dispatcher.InvokeAsync(async () =>
            {
                // Yeni aktorun köhnə oxunmamışları «yeni» deyil — baza xətti sıfırdan.
                detector.Reset();
                await RefreshBadgeAsync().ConfigureAwait(true);
            });
    }

    /// <summary>Zəng sayğacının yenilənmə tempi — sessiya yoxlaması ilə eyni (60 s).</summary>
    private const int NotificationBadgePollSeconds = 60;

    /// <summary>
    /// Sağ-aşağı söhbət düyməsini shell-in tək ViewModel-inə bağlayır. ViewModel UI sapında
    /// yaradılır (poll taymeri <c>DispatcherTimer</c>-dir və yaradıldığı sapın dispatcher-inə
    /// bağlanır).
    /// </summary>
    private void WireChatLauncher(MainWindow main)
    {
        if (main.FindName("ChatLauncher") is not KompasOS.UI.Views.Support.ChatLauncherView launcher)
        {
            _logger?.LogWarning("ChatLauncher tapılmadı — söhbət düyməsi bağlanmadı.");
            return;
        }
        launcher.DataContext = _host!.Services.GetRequiredService<KompasOS.UI.ViewModels.Support.ChatLauncherViewModel>();
    }

    /// <summary>
    /// Bir emalçı sinfi bir neçə hadisəni tutur; dispatcher isə hər hadisə üçün
    /// <c>IEnumerable&lt;IDomainEventHandler&lt;T&gt;&gt;</c> soruşur — hər interfeys eyni tək
    /// nüsxəyə yönəldilir ki, iki nüsxə yaranmasın.
    /// </summary>
    private static void AddNotificationHandler<TEvent>(IServiceCollection services)
        where TEvent : KompasOS.Core.Domain.IDomainEvent =>
        services.AddSingleton<KompasOS.Infrastructure.Database.IDomainEventHandler<TEvent>>(
            sp => (KompasOS.Infrastructure.Database.IDomainEventHandler<TEvent>)(object)
                sp.GetRequiredService<KompasOS.Infrastructure.Notifications.DomainEventNotifications>());

    /// <summary>
    /// Başlıqdakı ŞİRKƏT seçicisini vendor tenant reyestrinə bağlayır.
    ///
    /// <para>
    /// Seçici YALNIZ vendor Root sessiyasında görünür. Adi istifadəçinin seçəcəyi şirkət
    /// yoxdur və <c>SetActingTenant</c> onun üçün istisna atır — yəni element göstərilsəydi
    /// tək edə biləcəyi şey xəta vermək olardı.
    /// </para>
    ///
    /// <para>
    /// <b>Tuple → record köçürməsi ŞƏRTDİR:</b> <see cref="IRootControlTenantDirectory"/>
    /// <c>ValueTuple</c> qaytarır, onun üzvləri isə FIELD-dir. WPF binding field-ləri
    /// GÖRMÜR — birbaşa bind etsək siyahı sükutla BOŞ görünərdi (portun öz sənədində də
    /// yazılıb).
    /// </para>
    /// </summary>
    private void WireCompanyPicker(MainWindow main)
    {
        var header = main.FindName("AppHeader") as KompasOS.UI.Controls.HaulixShell.AppHeader;
        if (header is null)
        {
            _logger?.LogWarning("AppHeader tapılmadı — şirkət seçicisi bağlanmadı.");
            return;
        }

        var actor = _host!.Services.GetRequiredService<ICurrentActorContext>();
        var directory = _host.Services.GetRequiredService<KompasOS.Core.Interfaces.IRootControlTenantDirectory>();

        // Siyahı popup HƏR açılanda yenidən oxunur: vendor yeni müştəri şirkəti əlavə edərsə
        // onu dərhal görməlidir. Açılışda bir dəfə oxusaydıq, yeni şirkət yalnız proqram
        // yenidən başladıldıqdan sonra görünərdi.
        header.CompanySource = async ct =>
        {
            var rows = await directory.ListAsync(ct).ConfigureAwait(false);
            return rows
                .Select(r => new KompasOS.UI.Controls.HaulixShell.CompanyOption(
                    r.TenantId, r.CompanyName, r.Status))
                .ToList();
        };

        header.CompanySelected += (_, option) =>
        {
            try
            {
                // ── TƏKRAR-AUTENTİFİKASİYA QAPISI (cross-tenant keçid) ──
                //
                // NƏ SINMIŞDI: şirkət seçicisi vendor Root-u BAŞQA şirkətin məlumatına
                // tək bir siçan kliki ilə keçirirdi — heç bir təsdiq olmadan. Sistemdəki
                // ən imtiyazlı keçid budur: açıq qalmış Root sessiyası olan maşına fiziki
                // çıxışı olan hər kəs bütün müştərilərin məlumatını bir-bir gəzə bilərdi.
                // `SetActingTenant` Root qapısı qoyur, LAKİN o, «kim» sualına cavab verir,
                // «indi həqiqətən o adamdırmı» sualına yox.
                //
                // Seçimin LƏĞVİ (null) təsdiq tələb ETMİR: o, əhatəni daraldır, genişləndirmir.
                if (option?.TenantId is Guid target && !RequireReauth(actor, "şirkət keçidi"))
                {
                    header.SelectedCompany = null;
                    return;
                }

                actor.SetActingTenant(option?.TenantId);

                // İmtiyazlı keçid AUDİTƏ düşür — kim, nə vaxt, hansı şirkətə.
                _ = AuditCompanySwitchAsync(actor, option?.TenantId);
            }
            catch (Exception ex)
            {
                // UI HƏQİQƏTİ göstərməlidir: seçim tətbiq olunmayıbsa düymə də seçilmiş
                // görünməməlidir, əks halda istifadəçi başqa şirkətlə işlədiyini sanar.
                _logger?.LogError(ex, "Şirkət seçimi tətbiq olunmadı.");
                header.SelectedCompany = null;
            }
        };

        // Görünmə və təmizlənmə. Login/çıxış şirkət seçimini sıfırlayır — seçici də ilkin
        // vəziyyətə qayıtmalıdır, yoxsa ekranda köhnə şirkətin adı qalar.
        void Sync()
        {
            var isRoot = actor.IsAuthenticated && actor.CurrentScope.IsRoot;
            header.IsCompanyPickerVisible = isRoot;
            if (!isRoot)
            {
                header.SelectedCompany = null;
                header.Companies = null;
            }
        }

        actor.AuthChanged += (_, _) =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) Sync();
            else d.BeginInvoke(new Action(Sync));
        };
        Sync();
    }

    /// <summary>
    /// İmtiyazlı əməliyyatdan ƏVVƏL şəxsiyyəti yenidən sübut etdirir.
    ///
    /// <para>
    /// <b>İKİ şərt birlikdə tələb olunur:</b> parol düzgün OLMALI, <b>və</b> təsdiq edən
    /// şəxs MƏHZ cari aktor olmalıdır. İkincisi olmasaydı, açıq Root sessiyasında istənilən
    /// başqa etibarlı hesabla təsdiq vermək mümkün olardı — yəni qapı forma xatirinə olar,
    /// heç nəyi qorumazdı.
    /// </para>
    ///
    /// <para>
    /// Yoxlama <c>IPasswordAuthenticator.LoginAsync</c> üzərindən gedir: yeni port metodu
    /// icad edilmir və mövcud lockout/throttle təkrar-autentifikasiyaya da tətbiq olunur.
    /// </para>
    ///
    /// <para>
    /// <b>Sükutla «keç» YOXDUR:</b> servis tapılmasa, istisna atılsa və ya kimlik uyğun
    /// gəlməsə — nəticə HƏMİŞƏ <c>false</c>-dur. Təhlükəsizlik qapısı nasazlıq halında
    /// açılmamalıdır.
    /// </para>
    /// </summary>
    private bool RequireReauth(ICurrentActorContext actor, string operationAz)
    {
        var auth = _host?.Services.GetService<KompasOS.Core.Interfaces.IPasswordAuthenticator>();
        if (auth is null)
        {
            _logger?.LogError("REAUTH_NO_AUTHENTICATOR op={Op} — qapı BAĞLI sayılır.", operationAz);
            return false;
        }

        var entered = Views.Shared.ReauthWindow.Prompt(
            $"Davam etmək üçün ({operationAz}) şəxsiyyətinizi təsdiqləyin. "
            + "Bu, başqa şirkətin məlumatına keçiddir və audit jurnalına yazılır.");

        if (entered is null) return false;   // istifadəçi imtina etdi

        try
        {
            var r = auth.LoginAsync(entered.Value.Username, entered.Value.Password)
                        .GetAwaiter().GetResult();

            var ok = r.Outcome == KompasOS.Core.Interfaces.PasswordLoginOutcome.Success
                     && r.EmployeeId == actor.ActorId;

            if (!ok)
            {
                _logger?.LogWarning(
                    "REAUTH_FAILED op={Op} outcome={Outcome} sameActor={Same}",
                    operationAz, r.Outcome, r.EmployeeId == actor.ActorId);
            }

            return ok;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "REAUTH_ERROR op={Op} — qapı BAĞLI sayılır.", operationAz);
            return false;
        }
    }

    /// <summary>Cross-tenant keçidi audit jurnalına yazır — uğursuzluq UI-ı dayandırmır.</summary>
    private async System.Threading.Tasks.Task AuditCompanySwitchAsync(ICurrentActorContext actor, Guid? target)
    {
        try
        {
            var audit = _host?.Services.GetService<KompasOS.Core.UseCases.IAuditLog>();
            if (audit is null) return;

            var action = target is Guid t
                ? $"vendor.company.switched:{t}"
                : "vendor.company.cleared";

            // Scope Root-dur (keçid yalnız vendor Root sessiyasında mümkündür) — audit
            // sətri məhz o kanalda, cross-tenant görünürlüklə yazılmalıdır.
            await audit.WriteAsync(action, actor.ActorId, actor.CurrentScope).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Keçid ARTIQ baş verib — auditin sınması onu geri qaytarmır. Ən azı jurnalda
            // qalsın ki, boşluq görünsün.
            _logger?.LogError(ex, "COMPANY_SWITCH_AUDIT_FAILED");
        }
    }

    /// <summary>
    /// Dropdown-da göstərilən maksimum bildiriş sayı. Qutu ARXİV deyil — son bildirişləri
    /// göstərir; tam tarixçə üçün ayrıca ekran lazımdır.
    /// </summary>
    private const int NotificationInboxLimit = 20;

    /// <summary>
    /// Ekranın yüklənməsini gözləmə həddi. <b>Root parametri DEYİL:</b> bu, diaqnostika
    /// alətinin öz səbri — məhsulun davranışına təsir etmir. Hədd olmasa sınmış bir ekran
    /// bütün qaçışı əbədi dayandırardı.
    /// </summary>
    private static readonly TimeSpan CaptureSettleTimeout = TimeSpan.FromSeconds(15);

    private async System.Threading.Tasks.Task CaptureAllViewsAsync(MainWindow main, NavigationService nav, string outDir)
    {
        var actor = _host!.Services.GetRequiredService<ICurrentActorContext>();

        // Əvvəl UNAUTH route-lar — AppHeader/AppSidebar/AppStatusBar gizli olsun deyə.
        //
        // SİYAHI ARTIQ ƏL İLƏ YAZILMIR (#84-lə eyni sinif qüsur): əvvəl həm bu, həm aşağıdakı
        // massiv sabit idi və `ProductionRoutePolicies.All`-dan SÜRÜŞMÜŞDÜ — yeni əlavə edilən
        // hər ekran skrinşot alətindən kənarda qalırdı, yəni orada gizlənən runtime qüsuru
        // (məs. təyin olunmamış XAML resurs açarı, sınmış binding) heç vaxt görünmürdü.
        // İndi mənbə TƏKDİR və sürüşmə struktur olaraq mümkün deyil.
        var preAuthRoutes = KompasOS.UI.Services.ProductionRoutePolicies.All
            .Where(r => r.Policy.PreAuthAllowed)
            .Select(r => r.Route)
            .ToArray();
        // Rədd edilən marşrutlar — sonda TOPLU şəkildə bildirilir (bax `CaptureRouteAsync`).
        var skipped = new List<string>();

        // Ölçü verilibsə pəncərə maksimal rejimdən çıxarılır: dar tərtibat yalnız
        // həqiqi dar pəncərədə üzə çıxır, `RenderTargetBitmap`-i kiçiltmək kifayət etmir
        // (o, artıq ARRANGE olunmuş ağacı çəkir).
        if (_captureSize is { } sz)
        {
            main.WindowState = WindowState.Normal;
            main.Width = sz.Width;
            main.Height = sz.Height;
            main.UpdateLayout();
        }

        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
        foreach (var route in preAuthRoutes)
            await CaptureRouteAsync(main, nav, outDir, route, "pre-auth", skipped);

        // İndi auth stub — qalan route-lar üçün actor set olunur.
        // Bu YALNIZ --capture-screens rejimidir; digər axınlarda mövcud login qapısı işləyir.
        //
        // `--capture-tenant` veriləndə REAL şirkət scope-u qurulur — yəni alət müştərinin
        // gördüyü ekranı render edir. Verilməyəndə Root (cross-tenant) sessiya: vendor
        // ekranlarını yoxlamaq üçün, lakin tenant-a bağlı ekranlar orada data yükləməyəcək.
        var tenantScope = _captureTenantId is Guid capTenantId
            ? KompasOS.Core.Domain.Auth.TenantScope.Create(capTenantId)
            : KompasOS.Core.Domain.Auth.TenantScope.Root;
        _logger?.LogInformation(
            "CAPTURE_SCOPE {Mode} tenant={Tenant} actor={Actor}",
            _captureTenantId is null ? "ROOT (cross-tenant)" : "TENANT",
            _captureTenantId?.ToString() ?? "-",
            _captureActorId?.ToString() ?? "sintetik");
        var captureActorId = _captureActorId ?? Guid.NewGuid();

        // ─── FİLİAL ƏHATƏSİ — REAL LOGIN-LƏ EYNİ QAYDA ─────────────────────────
        //
        // Əvvəl hər rola AllStores verilirdi: mağaza meneceri çəkilişdə şirkətin bütün
        // işçilərini görürdü, real girişdə isə yalnız öz filialını görür (canlı QA, 2026-10-04).
        // Yəni «hər rol nə görür» gəzintisi filial sızması xətalarını tuta BİLMİRDİ. İndi real
        // işçi veriləndə əhatə onun bazadakı filialından `StoreScope.ForRole` ilə qurulur —
        // login də məhz onu çağırır. Sintetik aktorun filialı yoxdur, ona görə AllStores qalır.
        var captureStores = KompasOS.Core.Domain.Auth.StoreScope.AllStores(tenantScope);
        if (_captureActorId is Guid scopedActor && !tenantScope.IsRoot
            && KompasOS.Core.Domain.Auth.StoreScope.IsStoreBound(_captureRole))
        {
            var employees = _host?.Services.GetService<KompasOS.Core.Interfaces.IEmployeeRepository>();
            var row = employees is null
                ? null
                : await employees.GetByIdAsync(tenantScope.TenantId, scopedActor).ConfigureAwait(true);
            var resolved = KompasOS.Core.Domain.Auth.StoreScope.ForRole(
                tenantScope, _captureRole, row?.StoreId, row?.AssignedStoreIds);
            if (resolved is null)
            {
                // Real giriş belə hesabı RƏDD edir — daha geniş əhatə ilə çəkmək yanlış şəkil olardı.
                _logger?.LogError(
                    "CAPTURE_STORE_SCOPE_MISSING actor={Actor} role={Role} — işçi tapılmadı və ya filialı yoxdur; "
                    + "real giriş də rədd olunardı, gəzinti dayandırılır.",
                    scopedActor, _captureRole);
                await main.Dispatcher.InvokeAsync(() => Shutdown(3));
                return;
            }
            captureStores = resolved;
        }
        _logger?.LogInformation(
            "CAPTURE_STORE_SCOPE {Category} stores={Stores}",
            captureStores.Category, captureStores.StoreIds.Count);

        actor.SetAuthenticatedActor(
            captureActorId,
            _captureRole,
            tenantScope,
            captureStores);

        // ─── EFFEKTİV İCAZƏLƏR BAZADAN ──────────────────────────────────────
        //
        // Yüklənməsə `ICurrentActorContext` ROL DEFOLTLARINA düşür. Defolt dəst bazadakı
        // fərdi grant/revoke-dan GENİŞDİR, yəni gəzinti istifadəçinin HEÇ VAXT görmədiyi
        // ekranları açar və «işləyir» deyərdi. Real işçi ID-si verildikdə oxunur; sintetik
        // ID-də oxunacaq sətir yoxdur, ona görə defolt davranış qalır.
        if (_captureActorId is Guid realActor && !tenantScope.IsRoot)
        {
            try
            {
                var permissions = _host?.Services.GetService<KompasOS.Core.Interfaces.IPermissionService>();
                if (permissions is not null)
                {
                    var effective = await permissions
                        .ListEffectiveAsync(tenantScope, realActor).ConfigureAwait(true);
                    if (effective is not null)
                    {
                        actor.SetEffectivePermissions(effective);
                        _logger?.LogInformation(
                            "CAPTURE_PERMISSIONS role={Role} flags={Count} — bazadan.",
                            _captureRole, effective.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                // Oxunmasa rol defoltları ilə davam edirik — gəzinti dayanmamalıdır,
                // lakin səbəb jurnalda qalır ki, hesabat yanlış oxunmasın.
                _logger?.LogWarning(ex, "CAPTURE_PERMISSIONS_FAILED — rol defoltlarına düşülür.");
            }
        }

        if (Views.Shared.KompasDialog.AutoDismissForAudit && _captureTenantId is Guid auditTenant)
        {
            _buttonAudit = new Diagnostics.ButtonPressAudit(_host!.Services, auditTenant);
            _buttonAudit.DoublePress = _pressTwice;

            // Modal pəncərə nəzarətçisi — native fayl seçicisi UI axınını dondurur və
            // onu yalnız AYRI axın bağlaya bilər (bax `ModalWatchdog` başlığı).
            var handle = new System.Windows.Interop.WindowInteropHelper(main).Handle;
            _modalWatchdog = new Diagnostics.ModalWatchdog(handle);
            _buttonAudit.Watchdog = _modalWatchdog;
        }

        // Qalan HƏR marşrut — eyni tək mənbədən. `license-blocked` PreAuth-dur, ona görə
        // yuxarıdakı dövrədə artıq çəkilib və burada təkrarlanmır.
        var routes = KompasOS.UI.Services.ProductionRoutePolicies.All
            .Where(r => !r.Policy.PreAuthAllowed)
            .Select(r => r.Route)
            .ToArray();

        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
        foreach (var route in routes)
            await CaptureRouteAsync(main, nav, outDir, route, "root", skipped);

        // ── İKİNCİ KEÇİD — KAMERA OPERATORU ──────────────────────────────────
        //
        // Root bəzi ekranları STRUKTUR olaraq görə BİLMƏZ və bu, qüsur deyil: `can_issue_fines`,
        // `can_verify_returns`, `can_override_return_time` anti-fraud vəzifə ayrılığına görə
        // yalnız kamera rolundadır (CLAUDE.md §5). Yəni tək Root keçidi ilə skrinşot dəsti
        // HEÇ VAXT tam ola bilməzdi — «cərimə ver» və «qayıdış təsdiqi» ekranları əbədi
        // çatışmazdı və səbəbi də görünməzdi.
        //
        // Rol dəyişikliyi YALNIZ YADDAŞDADIR (`SetAuthenticatedActor`) — bazaya heç nə
        // yazılmır və icazə qapısı da yan keçilmir: qapı sadəcə DOĞRU rolla yoxlanılır.
        // PRE-AUTH marşrutları TƏKRARLANMIR. `login` autentifikasiyadan SONRA açılsaydı,
        // şəkil mümkün olmayan vəziyyəti göstərərdi: login formu + daxil olmuş istifadəçinin
        // başlığı və menyusu. Onun pre-auth fazasında açılmaması REAL səbəbdəndir (boş
        // kirayəçidə ekran ilk quraşdırma sihirbazına yönləndirir) və elə o səbəb jurnalda
        // qalmalıdır — yanlış şəkil yox.
        //
        // YALNIZ ROOT GƏZİNTİSİNDƏ. Başqa rolun gəzintisinin sualı «BU ROL nə görür»dür; ikinci
        // keçid həmin rolun açılmayan ekranlarını sintetik kamera rolu ilə çəkib qovluğa qoyurdu
        // (canlı QA, 2026-10-04: menecerin qovluğunda «Müqayisə» şəkli vardı, halbuki menecerə
        // o ekran açılmır). Rədd edilən marşrutlar o halda olduğu kimi CAPTURE_SKIPPED qalır.
        var preAuthSet = new HashSet<string>(preAuthRoutes, StringComparer.Ordinal);
        if (_captureRole == KompasOS.Core.Domain.Auth.SystemRole.Root
            && skipped.Any(r => !preAuthSet.Contains(r)))
        {
            var retry = skipped.Where(r => !preAuthSet.Contains(r)).ToArray();
            skipped.RemoveAll(r => !preAuthSet.Contains(r));

            _logger?.LogInformation(
                "CAPTURE_SECOND_PASS role=CameraOperator routes={Routes}",
                string.Join(", ", retry));

            actor.SetAuthenticatedActor(
                _captureActorId ?? Guid.NewGuid(),
                KompasOS.Core.Domain.Auth.SystemRole.CameraOperator,
                tenantScope,
                KompasOS.Core.Domain.Auth.StoreScope.AllStores(tenantScope));

            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(1));
            foreach (var route in retry)
                await CaptureRouteAsync(main, nav, outDir, route, "camera", skipped);
        }

        // YEKUN SƏTRİ MƏCBURİDİR: əks halda «N fayl yarandı» görünər və neçəsinin
        // ÇƏKİLMƏDİYİ heç yerdə yazılmazdı.
        if (skipped.Count > 0)
        {
            _logger?.LogWarning(
                "CAPTURE_SKIPPED_TOTAL count={Count} routes={Routes} — bu marşrutlar HEÇ BİR "
                + "rolla açılmadı (icazə qapısı və ya ekranın öz yönləndirməsi).",
                skipped.Count, string.Join(", ", skipped));
        }
        else
        {
            _logger?.LogInformation("CAPTURE_SKIPPED_TOTAL count=0 — hər marşrut çəkildi.");
        }

        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(1));
        // BAĞLANTI XƏTASI HESABATI — çəkilişin əsl dəyəri buradadır.
        //
        // Şəkillər nəyin GÖRÜNDÜYÜNÜ göstərir; bu fayl nəyin İŞLƏMƏDİYİNİ. Ölü düymə
        // şəkildə normal görünür, ona görə auditin gözü yalnız buradan keçir.
        if (_bindingErrors is not null)
        {
            try
            {
                var report = _bindingErrors.BuildReport();
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(outDir, "binding-errors.txt"), report,
                    System.Text.Encoding.UTF8);
                _logger?.LogInformation("BINDING_REPORT yazıldı: {Count} fərqli hal.",
                    _bindingErrors.Entries.Count);
            }
            catch (Exception ex)
            {
                // Hesabat yazıla bilmədi — çəkilişin özü onsuz da bitib, prosesi
                // öldürmək mənasızdır.
                _logger?.LogWarning(ex, "BINDING_REPORT_WRITE_FAILED");
            }
        }

        if (_buttonAudit is not null)
        {
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(outDir, "button-presses.txt"),
                    _buttonAudit.BuildReport(), System.Text.Encoding.UTF8);
                _logger?.LogInformation(
                    "BUTTON_PRESS_REPORT yazıldı: {Count} basış, {Dialogs} modal pəncərə bağlandı.",
                    _buttonAudit.Count, _modalWatchdog?.ClosedCount ?? 0);
                _modalWatchdog?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "BUTTON_PRESS_REPORT_WRITE_FAILED");
            }
        }

        // ÖLÜ DÜYMƏ HESABATI — bağlantı hesabatının qardaşı.
        //
        // Bağlantı hesabatı bağlantının SINDIĞINI tutur; bu, NƏTİCƏYƏ baxır: əmr
        // yerindədirmi. Xassə mövcud olub həmişə `null` qaytaranda bağlantı xətası
        // YOXDUR, düymə isə ölüdür — o hal yalnız buradan görünür.
        try
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(outDir, "dead-controls.txt"),
                KompasOS.UI.Services.InteractionAudit.BuildReport(_deadControls),
                System.Text.Encoding.UTF8);
            _logger?.LogInformation("DEAD_CONTROL_REPORT yazıldı: {Count} xam tapıntı.",
                _deadControls.Count);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "DEAD_CONTROL_REPORT_WRITE_FAILED");
        }

        await main.Dispatcher.InvokeAsync(() => Shutdown(0));
    }

    /// <summary>
    /// İŞ GÜNÜ SSENARİSİNİ icra edir və hesabatı yazır.
    ///
    /// <para>
    /// <b>Niyə proqramın İÇİNDƏ, ayrı alət deyil:</b> use-case-lərin 74-ü DI konteynerində
    /// qurulur və onların asılılıq qrafı (repozitoriya, saat, audit, icazə servisi) məhz
    /// burada tamamlanır. Ayrı konsol aləti həmin qrafı TƏKRAR qurmalı olardı — və o
    /// nüsxə zamanla sürüşərdi, yəni ssenari proqramın həqiqi davranışını yox, öz
    /// nüsxəsini yoxlayardı.
    /// </para>
    /// </summary>
    /// <summary>
    /// QA datasetini genişləndirir. Ssenari ilə EYNİ mühafizə: ID-lər env-dən gəlir,
    /// verilməsə heç nə edilmir (bax <see cref="_seedQa"/>).
    /// </summary>
    private async System.Threading.Tasks.Task RunQaSeedAsync(int stores, int employees)
    {
        try
        {
            static Guid? EnvGuid(string key) =>
                Guid.TryParse(Environment.GetEnvironmentVariable(key), out var value) && value != Guid.Empty
                    ? value : null;

            var tenantId = EnvGuid("KOMPASOS_SCENARIO_TENANT");
            var ceoId = EnvGuid("KOMPASOS_SCENARIO_CEO");

            if (tenantId is null || ceoId is null)
            {
                _logger?.LogWarning(
                    "QA_SEED_SKIPPED — KOMPASOS_SCENARIO_TENANT/_CEO verilməyib; "
                    + "defolt şirkət QƏSDƏN yoxdur (müştəri bazasına təsadüfi yazının qarşısı).");
            }
            else
            {
                var seeder = new Diagnostics.QaDatasetSeeder(_host!.Services, tenantId.Value);
                await seeder.RunAsync(ceoId.Value, stores, employees).ConfigureAwait(false);
                _logger?.LogInformation("QA_SEED_DONE{Newline}{Report}", Environment.NewLine, seeder.Report);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "QA_SEED_FAILED");
        }

        await Dispatcher.InvokeAsync(() => Shutdown(0));
    }

    private async System.Threading.Tasks.Task RunWorkdayScenarioAsync(string outDir)
    {
        var report = new Diagnostics.ScenarioReport();
        var reportName = "workday.txt";

        try
        {
            static Guid? EnvGuid(string key) =>
                Guid.TryParse(Environment.GetEnvironmentVariable(key), out var value) && value != Guid.Empty
                    ? value : null;

            var tenantId = EnvGuid("KOMPASOS_SCENARIO_TENANT");
            var storeId = EnvGuid("KOMPASOS_SCENARIO_STORE");
            var ceoId = EnvGuid("KOMPASOS_SCENARIO_CEO");
            var rootId = EnvGuid("KOMPASOS_SCENARIO_ROOT");

            // `KOMPASOS_SCENARIO_PART=backup` — yalnız ehtiyat nüsxə ssenarisi (bax
            // `Diagnostics.BackupScenario`). Mağaza/Root lazım deyil, qovluq və şifrə isə MƏCBURİDİR:
            // defolt qovluq müştəri kompüterində gözlənilməz yerə fayl yazardı.
            if (string.Equals(Environment.GetEnvironmentVariable("KOMPASOS_SCENARIO_PART"), "backup",
                    StringComparison.OrdinalIgnoreCase))
            {
                reportName = "backup.txt";
                var folder = Environment.GetEnvironmentVariable("KOMPASOS_SCENARIO_BACKUP_DIR");
                var password = Environment.GetEnvironmentVariable("KOMPASOS_SCENARIO_BACKUP_PASSWORD");
                if (tenantId is null || ceoId is null
                    || string.IsNullOrWhiteSpace(folder) || string.IsNullOrEmpty(password))
                {
                    report.Note("KOMPASOS_SCENARIO_TENANT/_CEO/_BACKUP_DIR/_BACKUP_PASSWORD verilməyib — ssenari işə düşmədi.");
                }
                else
                {
                    var reportPath = System.IO.Path.Combine(outDir, reportName);
                    var backup = new Diagnostics.BackupScenario(
                        _host!.Services, report, tenantId.Value, ceoId.Value, folder, password)
                    {
                        Checkpoint = r =>
                        {
                            try { System.IO.File.WriteAllText(reportPath, r.Build(), System.Text.Encoding.UTF8); }
                            catch (Exception) { /* aralıq yazı uğursuzluğu qaçışı dayandırmır */ }
                        },
                    };
                    await backup.RunAsync().ConfigureAwait(false);
                }
            }
            // ID-lər MƏCBURİDİR. Defolt qoysaydıq alət təsadüfən müştərinin real
            // şirkətində yazı apara bilərdi — bu, geri qaytarıla bilməyən səhvdir.
            else if (tenantId is null || storeId is null || ceoId is null || rootId is null)
            {
                report.Note("KOMPASOS_SCENARIO_TENANT/_STORE/_CEO/_ROOT verilməyib — ssenari işə düşmədi.");
            }
            else
            {
                var reportPath = System.IO.Path.Combine(outDir, "workday.txt");
                var scenario = new Diagnostics.WorkdayScenario(
                    _host!.Services, report, tenantId.Value, storeId.Value)
                {
                    // Hər mərhələdən sonra diskə yaz — uzun qaçış yarıda kəsilsə də
                    // əldə nəticə qalsın.
                    Checkpoint = r =>
                    {
                        try { System.IO.File.WriteAllText(reportPath, r.Build(), System.Text.Encoding.UTF8); }
                        catch (Exception) { /* aralıq yazı uğursuzluğu qaçışı dayandırmır */ }
                    },
                };
                await scenario.RunAsync(ceoId.Value, rootId.Value).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            report.Note("SSENARİ DAYANDI: " + ex);
        }

        try
        {
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(outDir, reportName), report.Build(), System.Text.Encoding.UTF8);
            _logger?.LogInformation(
                "SCENARIO_REPORT yazıldı: {Passed} keçdi, {Failed} tapıntı.", report.Passed, report.Failed);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "SCENARIO_REPORT_WRITE_FAILED");
        }

        await Dispatcher.InvokeAsync(() => Shutdown(0));
    }

    /// <summary>
    /// Bir marşrutu çəkir — LAKİN yalnız naviqasiya HƏQİQƏTƏN baş veribsə.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="NavigationService.NavigateTo(string)"/> icazə qapısından
    /// keçməyəndə sükutla qayıdır (yalnız snackbar göstərir) — istisna ATMIR. Alət isə buna
    /// baxmadan pəncərəni çəkirdi, yəni ƏVVƏLKİ ekranın pikselləri YENİ marşrutun adı ilə
    /// fayla yazılırdı. Nəticə: <c>attendance-approval.png</c> faktiki olaraq kamera seçimi
    /// ekranını göstərirdi. Bu, boş faylda̧n PİSDİR: fayl var, açılır, inandırıcı görünür və
    /// YANLIŞDIR — sənədləşməyə və audit-ə məhz o düşür.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə fayl ÜMUMİYYƏTLƏ yazılmır:</b> «icazə yoxdur» yazan sintetik şəkil çəkmək də
    /// olardı, lakin o, məhsulun real ekranı kimi arxivə düşərdi. Faylın OLMAMASI — jurnalda
    /// isə səbəbin OLMASI — birmənalıdır.
    /// </para>
    /// </summary>
    private async System.Threading.Tasks.Task CaptureRouteAsync(
        MainWindow main, NavigationService nav, string outDir,
        string route, string phase, List<string> skipped)
    {
        try
        {
            // Bağlantı xətaları BU ekranın adına yazılsın.
            _bindingErrors?.SetScreen(route);

            await main.Dispatcher.InvokeAsync(() => nav.NavigateTo(route));
            var settled = await WaitUntilSettledAsync(main, nav);

            var current = await main.Dispatcher.InvokeAsync(() => nav.CurrentRoute);
            if (!string.Equals(current, route, StringComparison.Ordinal))
            {
                skipped.Add(route);
                _logger?.LogWarning(
                    "CAPTURE_SKIPPED route={Route} current={Current} phase={Phase} — "
                    + "naviqasiya baş vermədi (icazə qapısı VƏ YA ekranın öz yönləndirməsi); "
                    + "əvvəlki ekran YAZILMADI.",
                    route, current ?? "-", phase);
                return;
            }

            // HƏDD DOLUBSA fayl YAZILMIR. Səbəb: bu ekranlar yüklənmə uğursuzluğunda MODAL
            // `MessageBox` açır (bax `HandleOutcome`) — dialoq bloklayır, yükləmə pərdəsi isə
            // arxada qalır. Çəkilən şəkil ekranın öz səthini deyil, əbədi «Yüklənir…» anını
            // göstərərdi; bu, yanlış şəkildir və arxivə məhz o düşərdi.
            if (!settled)
            {
                // Modal dialoq açıq ola bilər. `KompasDialog` — sistem MessageBox-undan
                // fərqli olaraq — adi WPF pəncərəsidir, ona görə onu TAPMAQ, çəkmək və
                // BAĞLAMAQ mümkündür. Sistem MessageBox-u ilə bu heç cür alınmırdı: ekran
                // əbədi «Yüklənir…» kimi qalırdı və şəkil yazıla bilmirdi.
                var dismissed = await main.Dispatcher.InvokeAsync(
                    () => DismissBlockingDialog(outDir, route));

                if (dismissed)
                {
                    settled = await WaitUntilSettledAsync(main, nav);
                }

                if (!settled)
                {
                    skipped.Add(route);
                    _logger?.LogWarning(
                        "CAPTURE_SKIPPED route={Route} phase={Phase} — ekran {Timeout} saniyə "
                        + "ərzində yüklənməsini bitirmədi; şəkil YAZILMADI.",
                        route, phase, CaptureSettleTimeout.TotalSeconds);
                    return;
                }
            }

            // ƏVVƏLKİ ekranın toast-ı təmizlənir. Snackbar 3 saniyə görünür və marşrutlar
            // ardıcıl çəkildiyi üçün rədd edilmiş bir naviqasiyanın mesajı («Bu bölmə üçün
            // səlahiyyətiniz yoxdur») NÖVBƏTİ ekranın şəklinə düşürdü — yəni şəkil orada
            // olmayan bir xəbərdarlığı göstərirdi.
            await main.Dispatcher.InvokeAsync(() =>
            {
                _host?.Services.GetService<MaterialDesignThemes.Wpf.SnackbarMessageQueue>()?.Clear();

                // NÖVBƏNİ TƏMİZLƏMƏK KİFAYƏT DEYİL. `Clear()` yalnız gözləyən mesajları atır;
                // Snackbar kontrolu isə açıq vəziyyətdə qalır və BOŞ, açıq-boz yumru zolaq
                // kimi render olunur (skrinşot auditində üç ekranda «sınıq element» kimi
                // bildirildi). `IsActive=false` onu yığır.
                if (main.FindName("GlobalSnackbar") is MaterialDesignThemes.Wpf.Snackbar snackbar)
                    snackbar.IsActive = false;
            });

            // Yığılma animasiyası bitsin — əks halda zolaq yarı-açıq halda çəkilir.
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromMilliseconds(400));

            await main.Dispatcher.InvokeAsync(
                () => CaptureWindowToPng(main, System.IO.Path.Combine(outDir, $"{route}.png")));

            // DÜYMƏ BASMA AUDİTİ — şəkildən SONRA, çünki basış ekranı dəyişdirir.
            if (_buttonAudit is not null)
                await _buttonAudit.PressAllAsync(main, route).ConfigureAwait(true);

            // ÖLÜ DÜYMƏ AUDİTİ — şəkil çəkildikdən SONRA, eyni render olunmuş ağac üzərində.
            // Şəkil nəyin göründüyünü, bu isə nəyin İŞLƏDİYİNİ yoxlayır.
            var dead = await main.Dispatcher.InvokeAsync(
                () => KompasOS.UI.Services.InteractionAudit.Inspect(main, route));
            _deadControls.AddRange(dead);

            _logger?.LogInformation("Captured ({Phase}): {Route}", phase, route);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Capture uğursuz: {Route}", route);
        }
    }

    /// <summary>
    /// Ekran YÜKLƏNMƏSİNİ bitirənə qədər gözləyir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> alət naviqasiyadan sonra sabit 1200 ms gözləyib çəkirdi. Şəbəkədən
    /// oxuyan ekranlar (cərimə icmalı, istisna qutusu, fövqəladə giriş, sənəd uyğunluğu) bu
    /// müddətdə hazır olmurdu və şəkilə «Yüklənir…» spinneri, bəzən isə bütün ekranı örtən
    /// yükləmə pərdəsi düşürdü. Yəni skrinşot məhsulun REAL səthini deyil, keçici anı
    /// göstərirdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə sadəcə daha uzun gözləmə DEYİL:</b> sabit 5 saniyə 66 marşrutda beş dəqiqə
    /// əlavə vaxt deməkdir və YENƏ zəmanət vermir. ViewModel-in öz <c>IsBusy</c> bayrağı
    /// dəqiq cavabdır — o, yükləmənin bitdiyini bilən yeganə yerdir.
    /// </para>
    ///
    /// <para>
    /// <b>Refleksiya QƏSDƏNdir:</b> ViewModel-lərin ortaq bazası yoxdur (hər biri
    /// <c>ObservableObject</c>-dan törəyir) və yalnız SKRİNŞOT ALƏTİ üçün ümumi interfeys
    /// əlavə etmək 60+ sinifi alətin ehtiyacına uyğunlaşdırmaq olardı. Bayrağı olmayan
    /// ekran sadəcə qısa gözləmə ilə keçir.
    /// </para>
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> WaitUntilSettledAsync(
        MainWindow main, NavigationService nav)
    {
        // Render + ilk binding üçün minimal pauza — bayraq hələ qalxmamış oxunmasın.
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromMilliseconds(400));

        // İKİ ARDICIL «məşğul deyil» oxunuşu tələb olunur. Bir oxunuş yarış açırdı:
        // yükləmə `Loaded` hadisəsində başlayır və bayraq hələ QALXMAMIŞ oxunsaydı, alət
        // dərhal çəkirdi — «Plugin idarəetməsi» ekranı məhz belə yükləmə pərdəsi ilə düşdü.
        var deadline = DateTime.UtcNow + CaptureSettleTimeout;
        var calmReadings = 0;
        var settled = false;
        while (DateTime.UtcNow < deadline)
        {
            var busy = await main.Dispatcher.InvokeAsync(() => IsViewBusy(nav.CurrentView));
            if (busy == true) { calmReadings = 0; }
            else if (++calmReadings >= 2) { settled = true; break; }
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        // Yükləmə bitdikdən sonra WPF-in siyahını çəkməsi üçün son pauza.
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromMilliseconds(500));
        return settled;
    }

    /// <summary>
    /// Ekranı bloklayan modal <see cref="Views.Shared.KompasDialog"/>-u tapır, ayrıca fayla
    /// çəkir və bağlayır. Dialoq yoxdursa <c>false</c>.
    ///
    /// <para>
    /// Dialoq şəkli <c>dialog-&lt;marşrut&gt;.png</c> adı ilə yazılır — marşrut fayllarından
    /// AYRILSIN deyə: o, ekranın səthi deyil, onun üstündəki xəbərdarlıqdır.
    /// </para>
    /// </summary>
    private bool DismissBlockingDialog(string outDir, string route)
    {
        var dialog = Current?.Windows.OfType<Views.Shared.KompasDialog>().FirstOrDefault();
        if (dialog is null) return false;

        try
        {
            CaptureWindowToPng(dialog, System.IO.Path.Combine(outDir, $"dialog-{route}.png"));
            _logger?.LogInformation(
                "CAPTURE_DIALOG route={Route} title={Title} — dialoq çəkildi və bağlandı.",
                route, dialog.Title);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "CAPTURE_DIALOG_FAILED route={Route}", route);
        }

        dialog.Close();
        return true;
    }

    /// <summary>Yükləmə bayrağı: <c>true</c>/<c>false</c>, bayraq yoxdursa <c>null</c>.</summary>
    private static bool? IsViewBusy(System.Windows.Controls.UserControl? view)
    {
        var vm = view?.DataContext;
        if (vm is null) return null;

        foreach (var name in new[] { "IsBusy", "IsLoading" })
        {
            var prop = vm.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (prop?.PropertyType == typeof(bool) && prop.CanRead)
                return (bool)prop.GetValue(vm)!;
        }

        return null;
    }

    private static void CaptureWindowToPng(Window window, string path)
    {
        var w = (int)window.ActualWidth;
        var h = (int)window.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(window);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }

    /// <summary>
    /// Config faylı üçün machine-derived master açar (SPEC SEC-05 üslubu).
    /// **FAIL-CLOSED:** MachineGuid oxuna bilməzsə həmin maşında config açıla bilmir.
    /// Əgər dev-də test lazımdırsa `KOMPASOS_DEV_MASTER_KEY` env variable qoyulmalıdır — bu,
    /// aşkar seçimdir; sükutlu fallback DEYİL. Kiosk mühitində reyestr həmişə əlçatandır.
    /// Səbəb: sükutlu fallback bütün maşınlarda eyni açar → oğurlanmış config hər yerdə açılır.
    /// </summary>
    private static string GetMachineKey()
    {
        // Dev/test escape hatch — aşkar seçim (env var), sükutlu fallback deyil.
        var devKey = Environment.GetEnvironmentVariable("KOMPASOS_DEV_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(devKey)) return $"kompasos::dev::{devKey}";

        Exception? readError = null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = key?.GetValue("MachineGuid") as string;
            if (!string.IsNullOrEmpty(guid)) return $"kompasos::{guid}";
        }
        catch (Exception ex)
        {
            // Reyestr açmaq mümkün olmadı (icazə, WOW64, sandbox). Fail-CLOSED — sükutlu
            // universal baseline açar bütün belə maşınlarda eyni AES açarını verərdi, yəni
            // oğurlanmış kompasos.config-i eyni səhv rejimli hər maşında oxumaq olardı.
            readError = ex;
        }

        // Fail-closed: eyni universal fallback açara qayıtmırıq. Dev üçün KOMPASOS_DEV_MASTER_KEY
        // aşkar yol açarını verir; kiosk mühitində MachineGuid həmişə əlçatan olur.
        var msg = "MachineGuid oxunmadı — config açılmır (fail-closed). " +
                  "Dev-də KOMPASOS_DEV_MASTER_KEY qoy; prod-da quraşdırıcının reyestr icazəsini yoxla.";
        if (readError is not null) Log.Fatal(readError, msg);
        else Log.Fatal(msg);
        throw new InvalidOperationException(msg, readError);
    }
}
