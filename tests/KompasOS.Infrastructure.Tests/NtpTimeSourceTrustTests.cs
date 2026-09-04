using System;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Timekeeping;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-08 — vaxt artıq lokal OS saatından «etibarlı» sayılmır.
///
/// <para>
/// <b>Əvvəlki qüsur:</b> <c>SystemClock</c> konstruktorda <c>_lastSyncUtc = UtcNow</c> qoyurdu,
/// yəni AÇILIŞIN ÖZÜ 24 saatlıq «server-təsdiqli» pəncərə açırdı. Operator OS saatını dəyişib
/// proqramı yenidən başladırdı → cərimə <c>max(0, delay) * 2 + requested</c> SAXTA vaxt üzərində
/// hesablanırdı və bütün <c>TimeTrustLevel.Untrusted</c> qapıları ölü kod idi
/// (<c>MarkSyncFailed</c>/<c>MarkSyncSuccessful</c> sıfır çağırışlı, <c>NtpSyncWorker</c> yox).
/// </para>
/// </summary>
public class NtpTimeSourceTrustTests
{
    private static readonly DateTimeOffset Anchor = new(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);

    private const double MaxDrift = 60;      // NTP_MAX_DRIFT_SECONDS
    private const double SampleTtl = 1800;   // NTP_SAMPLE_TTL_SECONDS

    [Fact]
    public void Olcme_YOXDURSA_ServerVerified_QAYTARILMIR()
    {
        // ƏSAS İDDİA: boot güzəşti aradan qalxdı. Heç bir NTP ölçməsi olmadan vaxt
        // heç vaxt «server-təsdiqli» sayılmır.
        var source = new NtpTimeSource(() => Anchor, () => 0);

        var reading = source.Read();

        Assert.NotEqual(TimeTrustLevel.ServerVerified, reading.Trust);
        Assert.Equal(TimeTrustLevel.MonotonicEstimate, reading.Trust);
        Assert.Null(reading.DriftSeconds);
    }

    [Fact]
    public void Olcme_Hedd_Daxilindedirse_ServerVerified()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);

        var (exceeded, cleared) = source.Accept(Sample(offset: 2.5, at: ticks), MaxDrift, SampleTtl);

        Assert.False(exceeded);
        Assert.False(cleared);
        var reading = source.Read();
        Assert.Equal(TimeTrustLevel.ServerVerified, reading.Trust);
        // Ofset TƏTBİQ olunur — vaxt serverin saatına yaxınlaşdırılır.
        Assert.Equal(Anchor.AddSeconds(2.5), reading.Now);
    }

    [Fact]
    public void Surusme_Heddi_Asirsa_Untrusted_Ve_Kritik_Emeliyyatlar_Bloklanir()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);

        var (exceeded, _) = source.Accept(Sample(offset: 1200, at: ticks), MaxDrift, SampleTtl);

        Assert.True(exceeded);
        Assert.Equal(TimeTrustLevel.Untrusted, source.Read().Trust);
    }

    [Fact]
    public void MENFI_Surusme_De_Etibarsizdir()
    {
        // Saatı GERİ çəkmək gecikməni və cəriməni «silir» — mütləq qiymət yoxlanılır.
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);

        source.Accept(Sample(offset: -1200, at: ticks), MaxDrift, SampleTtl);

        Assert.Equal(TimeTrustLevel.Untrusted, source.Read().Trust);
    }

    [Fact]
    public void MANDAL_NTP_Bloklamaqla_Acilmir()
    {
        // Hücum: saatı dəyiş → NTP trafikini blokla → ölçmə köhnəlir → blok itsin.
        // Mandal məhz bunu bağlayır: köhnəlmiş ölçmə blokdan QURTARMIR.
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);
        source.Accept(Sample(offset: 1200, at: ticks), MaxDrift, SampleTtl);

        // TTL-dən çox vaxt keçir və bütün sorğular uğursuz olur.
        ticks += (long)(SampleTtl * 1000) + 60_000;
        source.RecordFailure();
        source.RecordFailure();

        var reading = source.Read();
        Assert.Equal(TimeTrustLevel.Untrusted, reading.Trust);
        Assert.Equal(1200, reading.DriftSeconds);   // SON PİS DƏYƏR saxlanılır
    }

    [Fact]
    public void MANDAL_Yalniz_TEZE_Ve_Hedd_Daxilinde_Olcme_Ile_Acilir()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);
        source.Accept(Sample(offset: 1200, at: ticks), MaxDrift, SampleTtl);
        Assert.Equal(TimeTrustLevel.Untrusted, source.Read().Trust);

        ticks += 300_000;
        var (exceeded, cleared) = source.Accept(Sample(offset: 1.0, at: ticks), MaxDrift, SampleTtl);

        Assert.False(exceeded);
        Assert.True(cleared);
        Assert.Equal(TimeTrustLevel.ServerVerified, source.Read().Trust);
    }

    [Fact]
    public void Kohnelmis_Olcme_ServerVerified_SAYILMIR()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);
        source.Accept(Sample(offset: 1.0, at: ticks), MaxDrift, SampleTtl);
        Assert.Equal(TimeTrustLevel.ServerVerified, source.Read().Trust);

        ticks += (long)(SampleTtl * 1000) + 1000;

        // Köhnəlmiş ölçmə «yoxlanmayıb» sayılır — nə ServerVerified, nə Untrusted.
        var reading = source.Read();
        Assert.Equal(TimeTrustLevel.MonotonicEstimate, reading.Trust);
        // Ofset də tətbiq olunmur: köhnə düzəliş indiki anı yalnız daha da uzaqlaşdıra bilər.
        Assert.Equal(Anchor, reading.Now);
    }

    // ─────────────────── SystemClock inteqrasiyası ─────────────────── //

    [Fact]
    public async Task SystemClock_NTP_Menbeyi_Olmadan_ServerVerified_QAYTARMIR()
    {
        var clock = new SystemClock(ntp: null);

        var (_, trust) = await clock.NowAsync();

        Assert.NotEqual(TimeTrustLevel.ServerVerified, trust);
    }

    [Fact]
    public async Task SystemClock_Etibar_Seviyyesini_NTP_Menbeyinden_Goturur()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);
        var clock = new SystemClock(source);

        // Ölçmə yoxdur → yoxlanılmamış.
        Assert.Equal(TimeTrustLevel.MonotonicEstimate, (await clock.NowAsync()).Trust);

        source.Accept(Sample(offset: 1.0, at: ticks), MaxDrift, SampleTtl);
        var ok = await clock.NowAsync();
        Assert.Equal(TimeTrustLevel.ServerVerified, ok.Trust);
        Assert.Equal(Anchor.AddSeconds(1.0), ok.ServerTime);

        source.Accept(Sample(offset: 900, at: ticks), MaxDrift, SampleTtl);
        Assert.Equal(TimeTrustLevel.Untrusted, (await clock.NowAsync()).Trust);
    }

    [Fact]
    public void Status_Diaqnostikasi_Mandali_Ve_Ugursuzluq_Sayini_Gosterir()
    {
        var ticks = 0L;
        var source = new NtpTimeSource(() => Anchor, () => ticks);
        source.Accept(Sample(offset: 900, at: ticks), MaxDrift, SampleTtl);
        source.RecordFailure();

        var status = source.Status;
        Assert.True(status.IsAlarmed);
        Assert.Equal(1, status.ConsecutiveFailures);
        Assert.Equal(MaxDrift, status.MaxDriftSeconds);
        Assert.Equal("pool.ntp.org", status.Server);
    }

    private static NtpSample Sample(double offset, long at) =>
        new("pool.ntp.org", offset, DelaySeconds: 0.02, Stratum: 2, MeasuredAtTicks: at);
}
