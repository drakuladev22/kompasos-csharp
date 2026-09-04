using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Timekeeping;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3/12 — server vaxtı mənbəyi.
///
/// <para>
/// <b>FAZA 6 / K-08 — VAXT ARTIQ LOKAL OS SAATI DEYİL.</b> Əvvəlki versiya:
/// <list type="bullet">
/// <item>konstruktorda <c>_lastSyncUtc = UtcNow</c> qoyub açılışı «sync olmuş» sayırdı —
/// operator OS saatını dəyişib proqramı yenidən başlatmaqla 24 saatlıq «etibarlı» pəncərə
/// açırdı;</item>
/// <item><c>MarkSyncFailed()</c>/<c>MarkSyncSuccessful()</c> layihədə SIFIR çağırışlı idi və
/// <c>NtpSyncWorker</c> ümumiyyətlə mövcud deyildi — yəni real sinxronizasiya mexanizmi
/// YOX idi;</item>
/// <item><c>NTP_MAX_DRIFT_SECONDS</c> Root parametri heç yerdə oxunmurdu.</item>
/// </list>
/// Nəticə: cərimə (<c>max(0, delay) * 2 + requested</c>) operatorun dəyişdirə bildiyi saat
/// üzərində hesablanırdı və bütün <c>Untrusted</c> qapıları ölü kod idi.
/// </para>
///
/// <para>
/// <b>İndi:</b> vaxt və etibar səviyyəsi <see cref="INtpTimeSource"/>-dan gəlir —
/// arxa fonda <see cref="NtpSyncWorker"/> real SNTP ölçməsi aparır, ofset tətbiq olunur,
/// sürüşmə həddi aşılanda mandal qoyulur. Üç halın fərqləndirilməsi və mandal məntiqi
/// <see cref="NtpTimeSource"/> sənədindədir.
/// </para>
///
/// <para>
/// <b>Mənbə verilməyibsə (<c>null</c>) — <see cref="TimeTrustLevel.MonotonicEstimate"/>,
/// heç vaxt <c>ServerVerified</c>.</b> Bu qol yalnız NTP qatı qurulmamış test/erkən-boot
/// üçündür; «ölçülməyib» ilə «ölçülüb və düzdür» hallarını qarışdırmaq K-08-in mahiyyəti idi.
/// </para>
/// </summary>
public sealed class SystemClock : IServerClock
{
    private readonly INtpTimeSource? _ntp;
    private readonly ILogger<SystemClock>? _log;

    public SystemClock(INtpTimeSource? ntp = null, ILogger<SystemClock>? log = null)
    {
        _ntp = ntp;
        _log = log;
    }

    public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(
        CancellationToken cancellationToken = default)
    {
        if (_ntp is null)
        {
            _log?.LogWarning(
                "CLOCK_NO_NTP_SOURCE — NTP mənbəyi qoşulmayıb; vaxt yoxlanılmamış sayılır " +
                "(trust=MonotonicEstimate).");
            return Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.MonotonicEstimate));
        }

        var reading = _ntp.Read();

        if (reading.Trust == TimeTrustLevel.Untrusted)
            _log?.LogCritical(
                "CLOCK_UNTRUSTED — saat sürüşməsi həddi aşıb (drift={Drift} s). " +
                "Vaxt-kritik əməliyyatlar bloklanır.", reading.DriftSeconds);
        else if (reading.Trust == TimeTrustLevel.MonotonicEstimate)
            _log?.LogDebug(
                "CLOCK_UNVERIFIED — təzə NTP ölçməsi yoxdur; vaxt server-təsdiqli sayılmır.");

        return Task.FromResult((reading.Now, reading.Trust));
    }
}
