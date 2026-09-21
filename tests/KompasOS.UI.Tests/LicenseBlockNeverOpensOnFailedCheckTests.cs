using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Licensing;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// NƏTİCƏSİZ LİSENZİYA YOXLAMASI BLOKU AÇMIR.
///
/// <para>
/// <b>Nə sınmışdı.</b> «Lisenziya bitib» örtüyündə «Yenilə» basılırdı; yoxlama şəbəkə/baza
/// nasazlığı ucbatından nəticə vermirdi və <c>LicenseGate</c> daxili vəziyyəti <c>null</c>
/// ilə əvəzləyirdi. <c>IsBlocked</c> isə «vəziyyət var və istifadəyə yararsızdır» deyir —
/// yəni <c>null</c> «bloklu deyil» sayılırdı. Örtük qalxır, proqramın içi (yan menyu,
/// başlıq, bölmə adları) bir anlığa görünür, sonrakı ürək döyüntüsü onu yenidən bağlayırdı.
/// </para>
///
/// <para>
/// «Müəyyən edə bilmədim» ≠ «hər şey qaydasındadır». Əks halda bloku açmağın ən asan yolu
/// şəbəkəni kəsmək olardı — yəni qapı heç bir şey qorumazdı.
/// </para>
/// </summary>
public class LicenseBlockNeverOpensOnFailedCheckTests
{
    /// <summary>
    /// Bloklu vəziyyət → yoxlama SINIR → blok QALIR.
    /// </summary>
    [Fact]
    public async Task A_failed_recheck_keeps_the_existing_block()
    {
        var source = new SwitchableLicenseSource { Mode = SourceMode.Blocked };
        var gate = NewGate(source);

        await gate.RefreshAsync();
        Assert.True(gate.IsBlocked, "Hazırlıq: qapı bloklu olmalı idi.");

        source.Mode = SourceMode.Throws;      // şəbəkə/baza nasazlığı
        await gate.RefreshAsync();

        Assert.True(gate.IsBlocked,
            "Nəticəsiz yoxlama bloku AÇDI — proqramın içi görünür və qapı mənasızdır.");
    }

    /// <summary>
    /// Nəticəsiz yoxlama <c>Changed</c> atəşləməməlidir: hadisə örtüyü yenidən qurur və
    /// istifadəçi bir anlıq sıçrayış görürdü. Vəziyyət dəyişmirsə hadisə də yoxdur.
    /// </summary>
    [Fact]
    public async Task A_failed_recheck_does_not_announce_a_state_change()
    {
        var source = new SwitchableLicenseSource { Mode = SourceMode.Blocked };
        var gate = NewGate(source);
        await gate.RefreshAsync();

        var fired = 0;
        gate.Changed += (_, _) => Interlocked.Increment(ref fired);

        source.Mode = SourceMode.Throws;
        await gate.RefreshAsync();

        Assert.Equal(0, fired);
    }

    /// <summary>
    /// UĞURLU yoxlama isə bloku AÇMALIDIR — düzəliş qapını «əbədi bağlı» etməməlidir.
    /// Bu test olmasa fail-closed davranış sükutla kilidə çevrilə bilərdi.
    ///
    /// <para>
    /// Bu test həm də İKİNCİ qüsuru tapdı: «Yenilə» keşli yolu çağırırdı və nəticə
    /// 15 dəqiqə köhnə qalırdı — ödəniş edilsə belə düymə heç nə dəyişmirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_successful_recheck_still_releases_the_block()
    {
        var source = new SwitchableLicenseSource { Mode = SourceMode.Blocked };
        var gate = NewGate(source);
        await gate.RefreshAsync();
        Assert.True(gate.IsBlocked);

        // `force: true` — «Yenilə» düyməsinin işlətdiyi yol. Keşli yol 15 dəqiqə köhnə
        // nəticə qaytarır, yəni düymə heç nə dəyişməzdi (bax `ILicenseGate.RefreshAsync`).
        source.Mode = SourceMode.Active;
        await gate.RefreshAsync(force: true);

        Assert.False(gate.IsBlocked, "Uğurlu yoxlamadan sonra blok açılmalıdır.");
    }

    // ─────────────────────────── qoşqu ───────────────────────────

    private static LicenseGate NewGate(SwitchableLicenseSource source) =>
        new(new LicenseStatusUseCase(source, new FixedClock(), new NoAudit()),
            new FixedConfig(),
            NullLogger<LicenseGate>.Instance);

    private enum SourceMode { Active, Blocked, Throws }

    /// <summary>Rejimi dəyişdirilə bilən lisenziya mənbəyi.</summary>
    private sealed class SwitchableLicenseSource : ILicenseTenantRepository
    {
        public SourceMode Mode { get; set; }

        public Task<LicenseTenantRecord?> GetAsync(Guid tenantId, CancellationToken ct = default) => Mode switch
        {
            // Nasazlıq: `LicenseStatusUseCase` bunu udmur, `LicenseGate` isə tutub
            // «oxuna bilmədi» mətni yazır — məhz həmin yol sınaqdan keçir.
            SourceMode.Throws => throw new InvalidOperationException("Baza əlçatmazdır."),

            SourceMode.Active => Task.FromResult<LicenseTenantRecord?>(
                new LicenseTenantRecord(tenantId, DateTimeOffset.UtcNow.AddYears(1),
                    GraceDays: 7, IsBlockedByVendor: false, LastPaymentAt: DateTimeOffset.UtcNow)),

            // Müddət 90 gün əvvəl bitib və güzəşt də keçib → istifadəyə yararsız.
            _ => Task.FromResult<LicenseTenantRecord?>(
                new LicenseTenantRecord(tenantId, DateTimeOffset.UtcNow.AddDays(-90),
                    GraceDays: 7, IsBlockedByVendor: false, LastPaymentAt: null)),
        };
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.ServerVerified));
    }

    /// <summary>Audit yazısı bu testin mövzusu deyil — sükutla udulur.</summary>
    private sealed class NoAudit : IAuditLog
    {
#pragma warning disable CS0618 // portun köhnə imzası — qoşqu onu implement etməlidir
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
#pragma warning restore CS0618
    }

    private sealed class FixedConfig : IConfigManager
    {
        private static readonly Guid Tenant = Guid.Parse("e3209df2-7ca9-4be2-aea0-fabde4459474");

        public string ConfigFilePath => "(test)";

        public bool Exists => true;

        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: null, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null, VendorSupabaseAnonKey: null,
                DeviceUuid: "test-device", TenantId: Tenant));
    }
}
