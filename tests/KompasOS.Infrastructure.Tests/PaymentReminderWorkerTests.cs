using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// #30 — ÖDƏNİŞ XATIRLATMASI PLANLAYICISININ DÖRD QAYDASI.
///
/// <para>
/// <b>Nə sınmışdı:</b> use-case, göndərici zənciri və idempotentlik jurnalı hazır idi,
/// lakin <c>RunAsync</c>-i çağıran heç nə yox idi — modul yalnız testlərdə işləyirdi.
/// Halqa əlavə olunanda üç səhv asanlıqla yarana bilər: (1) gündə bir dəfə qaydasını
/// pozmaq, (2) sxem hazır olmayanda günü «işləndi» saymaq, (3) bir müştərinin
/// uğursuzluğunun qalanlarını dayandırması. Hər üçü burada kilidlənir.
/// </para>
/// </summary>
public sealed class PaymentReminderWorkerTests
{
    /// <summary>Server saatı: 2026-03-10 — «7 gün qalıb» mərhələsi 2026-03-17 üçün düşür.</summary>
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    private static TenantBilling Due7Days => new(
        "11111111-1111-1111-1111-111111111111", "Alfa MMC", "alfa@example.az",
        new DateOnly(2026, 3, 17));

    [Fact]
    public async Task Tur_icra_olunur_və_mərhələ_möhürlənir()
    {
        var sender = new RecordingSender();
        var log = new RecordingLog();
        var worker = Build(new[] { Due7Days }, sender, log);

        Assert.Equal(ReminderTickResult.Ran, await worker.RunOnceAsync(CancellationToken.None));

        Assert.Single(sender.Sent);
        // Mərhələ açarı «tenant + offset» birləşməsidir — jurnal məhz onu saxlayır.
        Assert.Contains("11111111-1111-1111-1111-111111111111:-7", log.Marked);
    }

    [Fact]
    public async Task Eyni_gün_ikinci_tur_İŞLƏMİR()
    {
        var sender = new RecordingSender();
        var worker = Build(new[] { Due7Days }, sender, new RecordingLog());

        Assert.Equal(ReminderTickResult.Ran, await worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(ReminderTickResult.AlreadyRanToday, await worker.RunOnceAsync(CancellationToken.None));

        // Tik 6 saatlıqdır — gün ərzində dörd dəfə işə düşür, LAKİN göndəriş bir dəfədir.
        Assert.Single(sender.Sent);
    }

    /// <summary>
    /// ƏSAS ZƏMANƏT: miqrasiya tətbiq edilməyibsə gün MÖHÜRLƏNMİR. Möhürlənsəydi,
    /// operator səhər miqrasiyanı tətbiq edəndə həmin günün xatırlatmaları əbədi itərdi —
    /// növbəti tur yalnız sabahı görərdi.
    /// </summary>
    [Fact]
    public async Task Sxem_hazır_deyilsə_gün_MÖHÜRLƏNMİR()
    {
        var worker = Build(new[] { Due7Days }, new RecordingSender(), new RecordingLog(),
                           billing: new UnavailableBilling());

        Assert.Equal(ReminderTickResult.Blocked, await worker.RunOnceAsync(CancellationToken.None));

        // İkinci tik YENƏ cəhd edir (AlreadyRanToday DEYİL) — məhz istənilən davranış budur.
        Assert.Equal(ReminderTickResult.Blocked, await worker.RunOnceAsync(CancellationToken.None));
    }

    /// <summary>
    /// Qismən uğursuzluğa dözümlülük: bir müştəriyə göndəriş sınsa, qalanı DAVAM EDİR və
    /// uğursuz mərhələ möhür ALMIR (növbəti dövrdə yenidən cəhd).
    /// </summary>
    [Fact]
    public async Task Bir_müştəri_sınsa_qalanı_DAVAM_EDİR()
    {
        var alfa = Due7Days;
        var beta = new TenantBilling(
            "22222222-2222-2222-2222-222222222222", "Beta MMC", "beta@example.az",
            new DateOnly(2026, 3, 17));

        var sender = new RecordingSender { FailFor = "Alfa MMC" };
        var log = new RecordingLog();
        var worker = Build(new[] { alfa, beta }, sender, log);

        Assert.Equal(ReminderTickResult.Ran, await worker.RunOnceAsync(CancellationToken.None));

        Assert.Single(sender.Sent);
        Assert.Equal("Beta MMC", sender.Sent[0].TenantName);

        // Uğursuz mərhələ jurnala DÜŞMÜR — əks halda təkrar cəhd heç vaxt olmazdı.
        Assert.DoesNotContain("11111111-1111-1111-1111-111111111111:-7", log.Marked);
        Assert.Contains("22222222-2222-2222-2222-222222222222:-7", log.Marked);
    }

    // ─────────────────────────── qoşqular ───────────────────────────

    private static PaymentReminderWorker Build(
        IReadOnlyList<TenantBilling> tenants, IReminderSender sender, ISentReminderLog log,
        ITenantBillingSource? billing = null)
    {
        // Offset siyahısı AÇIQ ötürülür: sistem limiti oxunmasın deyə (`_offsetsPinned`),
        // yəni test planlayıcını yoxlayır, limit adapterini yox.
        var useCase = new PaymentRemindersUseCase(
            sender, log, PaymentRemindersUseCase.DefaultOffsetDays);

        return new PaymentReminderWorker(
            useCase,
            billing ?? new StaticBilling(tenants),
            new FixedClock(Now),
            NullLogger<PaymentReminderWorker>.Instance);
    }

    private sealed class StaticBilling : ITenantBillingSource
    {
        private readonly IReadOnlyList<TenantBilling> _rows;
        public StaticBilling(IReadOnlyList<TenantBilling> rows) => _rows = rows;

        public Task<IReadOnlyList<TenantBilling>> ListAsync(
            TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult(_rows);
    }

    /// <summary>Sxem hazır olmayan hal — anbar fail-loud davranır.</summary>
    private sealed class UnavailableBilling : ITenantBillingSource
    {
        public Task<IReadOnlyList<TenantBilling>> ListAsync(
            TenantScope tenantScope, CancellationToken ct = default) =>
            throw new NotSupportedException("Test: görünüş mövcud deyil.");
    }

    /// <summary>Sabit server saatı — planlayıcının «bugün» qərarı deterministik olmalıdır.</summary>
    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;

        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class RecordingSender : IReminderSender
    {
        public List<ReminderMessage> Sent { get; } = new();
        public string? FailFor { get; init; }

        public Task SendAsync(ReminderMessage message, CancellationToken ct = default)
        {
            if (FailFor is not null && message.TenantName == FailFor)
                throw new InvalidOperationException("Test: göndəriş sındı.");
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLog : ISentReminderLog
    {
        public HashSet<string> Marked { get; } = new(StringComparer.Ordinal);

        [Obsolete("Test qoşqusu — TenantScope overload-u istifadə olunur.")]
        public Task<bool> WasSentAsync(string stageKey, CancellationToken ct = default) =>
            Task.FromResult(Marked.Contains(stageKey));

        [Obsolete("Test qoşqusu — TenantScope overload-u istifadə olunur.")]
        public Task MarkSentAsync(string stageKey, DateTimeOffset sentAt, CancellationToken ct = default)
        {
            Marked.Add(stageKey);
            return Task.CompletedTask;
        }
    }
}
