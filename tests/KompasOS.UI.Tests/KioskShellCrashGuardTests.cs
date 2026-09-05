using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.ViewModels;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.Views.Kiosk;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-10 / K-11 — kiosk terminalının çökmə qapıları.
///
/// <para>
/// Kiosk tətbiqin ƏN ÇOX İŞLƏNƏN yoludur və mağazada terminal kimi işləyir: bir tutulmamış
/// istisna bütün növbəni işsiz qoyur. Əvvəl PIN, fasilə və çıxış handler-ləri
/// <c>async void</c> idi və gövdələrində <c>catch</c> yox idi — şəbəkə düşən kimi proses
/// ölürdü (<c>App.xaml.cs</c> tutulmamış istisnanı <c>Handled = false</c> ilə ötürür).
/// </para>
///
/// <para>
/// <b>Testin ölçdüyü şey:</b> istisna <see cref="SynchronizationContext"/>-ə çıxırmı.
/// WPF-də məhz oradan <c>DispatcherUnhandledException</c>-a və prosesin ölümünə gedirdi,
/// ona görə «tutulmamış istisna sayı = 0» burada «tətbiq çökmədi» deməkdir.
/// Paralel olaraq xətanın istifadəçiyə GÖRÜNƏN mətnə çevrildiyi də yoxlanılır — sükutla
/// udulmuş xəta işçi üçün donmuş ekrandan fərqlənmir.
/// </para>
/// </summary>
public class KioskShellCrashGuardTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ─────────────────────────── K-10: PIN yolu ───────────────────────────

    /// <summary>
    /// Şəbəkə düşüb: PIN doğrulaması istisna atır. Terminal ÇÖKMÜR və işçi səbəbi görür.
    /// </summary>
    [Fact]
    public void Pin_entry_survives_an_authentication_failure()
    {
        var f = new Fixture();
        f.Auth.Failure = new InvalidOperationException("DB əlçatmazdır");

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
        });

        Assert.Empty(f.Context.Unhandled);
        Assert.NotNull(f.PinPad);
        Assert.Contains("PIN yoxlanmadı", f.PinPad!.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Null(f.CurrentHome);
    }

    /// <summary>Konfiqurasiya oxunuşu düşəndə də eyni — PIN pad açılır, proses ölmür.</summary>
    [Fact]
    public void Startup_survives_a_config_failure()
    {
        var f = new Fixture();
        f.Config.Failure = new TimeoutException("config oxunmadı");

        f.Run(f.Start);

        Assert.Empty(f.Context.Unhandled);
        Assert.NotNull(f.PinPad);
    }

    /// <summary>
    /// PIN düzdür, LAKİN sessiya audit yazısı düşür. İşçi İÇƏRİ BURAXILIR (PIN doğrudur)
    /// və audit boşluğu ekranda görünür — sükutla udulmur.
    /// </summary>
    [Fact]
    public void A_failing_session_audit_does_not_crash_and_is_surfaced()
    {
        var f = new Fixture();
        f.Attendance.FailOn.Add(AttendanceEventType.SessionStart);

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
        });

        Assert.Empty(f.Context.Unhandled);
        Assert.NotNull(f.CurrentHome);
        Assert.Contains("qeydə alınmadı", f.CurrentHome!.FinesStatus ?? string.Empty, StringComparison.Ordinal);
    }

    // ─────────────────────────── K-11: fasilə / çıxış ───────────────────────────

    /// <summary>
    /// Fasilənin bitməsi yazılmır (DB xətası). Terminal ÇÖKMÜR, səbəb ana ekranda görünür.
    /// </summary>
    [Fact]
    public void The_break_flow_survives_an_attendance_write_failure()
    {
        var f = new Fixture();
        f.Attendance.FailOn.Add(AttendanceEventType.BreakEnd);

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
            f.RequestBreak();
        });

        Assert.Empty(f.Context.Unhandled);
        Assert.NotNull(f.CurrentHome);
        Assert.Contains("qeydə alınmadı", f.CurrentHome!.FinesStatus ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Çıxış axını da eynidir — istisna prosesi öldürmür.</summary>
    [Fact]
    public void The_logout_flow_survives_an_attendance_write_failure()
    {
        var f = new Fixture();
        f.Attendance.FailOn.Add(AttendanceEventType.SessionEnd);

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
            f.RequestLogout();
        });

        Assert.Empty(f.Context.Unhandled);
        // Sessiya HƏR HALDA bağlanır: yarımçıq sessiya növbəti işçinin başqasının adı ilə
        // işləməsi deməkdir. Yeni PIN pad açılıb və səbəb orada yazılıb.
        Assert.NotNull(f.PinPad);
        Assert.Contains("qeydə alınmadı", f.PinPad!.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Qayıdış kilidi açıla bilmirsə təkrar SƏRHƏDLİDİR.
    /// <para>
    /// Köhnə <c>while(true)</c> dialoq dərhal <c>false</c> qaytaranda UI thread-ini 100%
    /// CPU-da sonsuz fırladırdı — istifadəçi üçün bu, çökmüş proqramdır. İndi limit var və
    /// limit tükənəndə səbəb ekranda GÖRÜNÜR; uydurma «qayıtdı» qeydi YAZILMIR.
    /// </para>
    /// </summary>
    [Fact]
    public void The_break_end_lock_screen_retries_a_bounded_number_of_times()
    {
        var f = new Fixture { BreakEndAlwaysFails = true };

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
            f.RequestBreak();

            // SABİT müddət gözləmək OLMAZ: `RequestBreak` cəmi 1 saniyə pump edir və
            // sərhədli təkrar döngəsi (20-yə qədər dialoq) iki nüvəli CI agentində bundan
            // uzun çəkir. Nəticədə test yerli maşında yaşıl, CI-də qırmızı idi. İndi
            // ŞƏRTƏ görə gözlənilir — sürətli maşında dərhal qayıdır, yavaşında gözləyir.
            Assert.True(
                f.Context.PumpUntil(
                    () => (f.CurrentHome?.FinesStatus ?? string.Empty)
                        .Contains("Qayıdış təsdiqlənmədi", StringComparison.Ordinal),
                    Patience),
                "Sərhədli təkrar bitmədi — status mesajı görünmədi.");
        });

        Assert.Empty(f.Context.Unhandled);
        // Qoruma söndürülsəydi, dialoq «təhlükəsizlik dayanacağına» (50) qədər gedərdi.
        Assert.InRange(f.BreakEndPrompts, 1, 20);
        Assert.NotNull(f.CurrentHome);
        Assert.Contains("Qayıdış təsdiqlənmədi", f.CurrentHome!.FinesStatus ?? string.Empty, StringComparison.Ordinal);
        // Təsdiqlənməmiş qayıdış üçün BreakEnd hadisəsi YAZILMIR.
        Assert.DoesNotContain(AttendanceEventType.BreakEnd, f.Attendance.Written);
    }

    /// <summary>
    /// 8 simvoldan qısa cihaz UUID-i ilə terminal AÇILIR.
    /// <para><c>uuid[..8]</c> idi — belə quraşdırmada ekran açılmadan çökürdü.</para>
    /// </summary>
    [Fact]
    public void A_short_device_uuid_does_not_crash_the_terminal()
    {
        var f = new Fixture();
        f.Config.DeviceUuid = "kios";

        f.Run(() =>
        {
            f.Start();
            f.EnterPin();
        });

        Assert.Empty(f.Context.Unhandled);
        Assert.NotNull(f.CurrentHome);
    }

    // ═══════════════════════════ test qoşqusu ═══════════════════════════

    /// <summary>
    /// Ekran REAL <see cref="KioskShellViewModel"/>-dir; yalnız portlar və WPF-ə bağlı iki
    /// nöqtə (modal PIN dialoqu, səth qurulması) əvəz olunur. Dialoq/səth əvəzlənməsəydi
    /// test pəncərəsiz mühitdə ümumiyyətlə işləyə bilməzdi — çökmə qapıları isə həmin
    /// nöqtələrdən KƏNARDA, əsl kodda yoxlanılır.
    /// </summary>
    private sealed class Fixture
    {
        public FakeConfig Config { get; } = new();
        public FakeAuthenticator Auth { get; } = new();
        public FakeAttendance Attendance { get; } = new();
        public DispatcherLikeSynchronizationContext Context { get; } = new();
        public KioskShellViewModel ViewModel { get; }

        public KioskPinPadViewModel? PinPad { get; private set; }
        public EmployeeHomeViewModel? CurrentHome { get; private set; }

        /// <summary>Qayıdış kilidi HEÇ VAXT təsdiqlənmir — sərhədli təkrar testi üçün.</summary>
        public bool BreakEndAlwaysFails { get; init; }

        public int BreakEndPrompts { get; private set; }

        public Fixture()
        {
            ViewModel = new KioskShellViewModel(
                new EmptyServiceProvider(), Attendance, Auth, Config,
                NullLogger<KioskShellViewModel>.Instance)
            {
                BreakEndRetryDelay = TimeSpan.FromMilliseconds(1),
            };

            ViewModel.CreatePinPadSurface = vm => { PinPad = vm; return null; };
            ViewModel.CreateHomeSurface = vm => { CurrentHome = vm; return null; };
            ViewModel.ShowPinPrompt = (mode, _, _, _) =>
            {
                if (mode != BreakPinDialogMode.BreakEnd) return true;
                BreakEndPrompts++;
                // Təhlükəsizlik dayanacağı: qoruma söndürülsə test SONSUZ fırlanmasın,
                // sadəcə UĞURSUZ olsun (yuxarıdakı InRange).
                if (!BreakEndAlwaysFails || BreakEndPrompts >= 50) return true;
                return false;
            };
        }

        /// <summary>Test bədənini «UI thread» kontekstində icra edir və növbəni boşaldır.</summary>
        public void Run(Action body)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(Context);
            try
            {
                body();
                // Atəşlə-unut işlərin (və `async void` istisnalarının) çatması üçün pump.
                Context.Pump(TimeSpan.FromMilliseconds(300));
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }

        public void Start()
        {
            ViewModel.StartOnPinPad();
            Assert.True(
                Context.PumpUntil(() => PinPad is not null, Patience),
                "PIN pad açılmadı.");
        }

        /// <summary>İşçi 4 rəqəm yığır — sonuncu rəqəm hadisəni tetikləyir.</summary>
        public void EnterPin()
        {
            var pad = PinPad ?? throw new InvalidOperationException("PIN pad yoxdur.");
            foreach (var d in new[] { "1", "2", "3", "4" })
                pad.AppendDigitCommand.Execute(d);

            Context.Pump(TimeSpan.FromMilliseconds(300));
        }

        public void RequestBreak()
        {
            var home = CurrentHome ?? throw new InvalidOperationException("Ana ekran yoxdur.");
            home.StartBreakCommand.Execute(null);
            Context.Pump(TimeSpan.FromSeconds(1));
        }

        public void RequestLogout()
        {
            var home = CurrentHome ?? throw new InvalidOperationException("Ana ekran yoxdur.");
            home.LogoutCommand.Execute(null);
            Context.Pump(TimeSpan.FromSeconds(1));
        }
    }

    private sealed class FakeConfig : IConfigManager
    {
        public Exception? Failure { get; set; }
        public string DeviceUuid { get; set; } = "kiosk-terminal-01";

        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
        {
            if (Failure is not null) return Task.FromException<KompasConfig?>(Failure);
            return Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: null, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null, VendorSupabaseAnonKey: null,
                DeviceUuid: DeviceUuid, HashPepper: "pepper", HashPepperPrevious: null,
                TenantId: Tenant));
        }

        public bool Exists => true;
        public string ConfigFilePath => "test.config";
    }

    private sealed class FakeAuthenticator : IKioskPinAuthenticator
    {
        public Exception? Failure { get; set; }

        public Task<KioskAuthResult> AuthenticateAsync(
            Guid tenantId, Guid? storeId, string pin, CancellationToken cancellationToken = default)
        {
            if (Failure is not null) return Task.FromException<KioskAuthResult>(Failure);
            return Task.FromResult(new KioskAuthResult(
                KioskAuthOutcome.Success,
                EmployeeId: Employee, TenantId: tenantId, StoreId: Store,
                FullName: "Test İşçi", PositionName: "Satıcı"));
        }
    }

    /// <summary>
    /// Seçilmiş hadisə növlərində istisna atır — real
    /// <c>PostgresAttendanceEventLogger</c>-in davranışı (connectivity xətası offline
    /// buferə düşür, qalanları isə QƏSDƏN yuxarı atılır ki, çağıran istifadəçini
    /// xəbərdar etsin).
    /// </summary>
    private sealed class FakeAttendance : IAttendanceEventLogger
    {
        public HashSet<AttendanceEventType> FailOn { get; } = new();
        public List<AttendanceEventType> Written { get; } = new();

        public Task LogAsync(AttendanceEvent evt, CancellationToken cancellationToken = default)
        {
            if (FailOn.Contains(evt.Type))
                return Task.FromException(new InvalidOperationException($"{evt.Type} yazılmadı"));
            Written.Add(evt.Type);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Boş provayder: kiosk opsional use case-ləri (icazə, kataloq, ana ekran yükləyicisi)
    /// <c>GetService</c> ilə soruşur və <c>null</c>-a hazırdır — həmin yollar ayrıca
    /// test olunur, burada çökmə qapıları yoxlanılır.
    /// </summary>
    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
