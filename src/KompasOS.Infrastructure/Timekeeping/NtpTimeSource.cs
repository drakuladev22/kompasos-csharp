using System;
using KompasOS.Core.Domain.Attendance;

namespace KompasOS.Infrastructure.Timekeeping;

/// <summary>Bir <see cref="INtpTimeSource.Read"/> nəticəsi.</summary>
/// <param name="Now">Düzəlişli indiki an (ölçmə varsa <c>UtcNow + offset</c>).</param>
/// <param name="Trust">Bu anın nə qədər etibarlı olduğu.</param>
/// <param name="DriftSeconds">Ölçülmüş sürüşmə; heç ölçülməyibsə <c>null</c>.</param>
public readonly record struct NtpReading(DateTimeOffset Now, TimeTrustLevel Trust, double? DriftSeconds);

/// <summary>System Health Monitor sətri.</summary>
public readonly record struct NtpStatus(
    string? Server,
    double? DriftSeconds,
    bool IsFresh,
    bool IsAlarmed,
    int ConsecutiveFailures,
    double MaxDriftSeconds);

/// <summary>
/// Arxa fon NTP ölçməsinin PAYLAŞILAN vəziyyəti — yazan <see cref="NtpSyncWorker"/>,
/// oxuyan isə <c>SystemClock</c> (yəni bütün use case-lər).
/// </summary>
public interface INtpTimeSource
{
    /// <summary>Düzəlişli an + etibar səviyyəsi. Thread-safe.</summary>
    NtpReading Read();

    /// <summary>Diaqnostika sətri (System Health Monitor).</summary>
    NtpStatus Status { get; }
}

/// <summary>
/// FAZA 6 / K-08 — NTP ölçməsinin vəziyyət saxlayıcısı (latch daxil).
///
/// <para>
/// <b>ÜÇ HALIN FƏRQLƏNDİRİLMƏSİ</b> — Python <c>ntp.py</c> başlığındakı əsas dizayn qərarının
/// eynisi, C#-ın üç pilləli <see cref="TimeTrustLevel"/> enum-una oturdulub:
/// <list type="table">
/// <item><term>ölçülüb, hədd daxilində</term>
///   <description><see cref="TimeTrustLevel.ServerVerified"/> — bütün əməliyyatlar açıqdır.</description></item>
/// <item><term>ölçülüb, həddi AŞIR</term>
///   <description><see cref="TimeTrustLevel.Untrusted"/> — vaxt-kritik əməliyyatlar BLOKLANIR
///   (use case-lərdəki mövcud <c>trust == Untrusted</c> qapıları).</description></item>
/// <item><term>heç ölçülməyib / ölçmə köhnəlib</term>
///   <description><see cref="TimeTrustLevel.MonotonicEstimate"/> — icazə var, LAKİN qeydə alınır
///   və <c>requested_ntp_verified</c> sütununa <c>false</c> düşür.</description></item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə üçüncü hal bloklamır:</b> mağaza şəbəkəsində UDP/123 çox vaxt bağlı olur. Bunu
/// <c>Untrusted</c> saysaq, PIN handshake də daxil olmaqla bütün iş DAYANARDI — halbuki tətbiq
/// offline-first elan olunub. Python eyni qərarı verib. Kritik olan budur: bu hal HEÇ VAXT
/// <c>ServerVerified</c> qaytarmır, yəni «yoxlanmamış vaxt yoxlanmış kimi» möhürlənmir və
/// <c>NtpVerified</c> bayrağı yalanmır.
/// </para>
///
/// <para>
/// <b>BOOT GÜZƏŞTİ ARADAN QALDIRILDI:</b> əvvəlki <c>SystemClock</c> konstruktorda
/// <c>_lastSyncUtc = UtcNow</c> qoyaraq açılışı «sync olmuş» sayırdı — yəni operator OS
/// saatını dəyişib proqramı yenidən başlatmaqla 24 saatlıq «etibarlı» pəncərə açırdı və cərimə
/// saxta vaxt üzərində hesablanırdı. İndi ölçmə OLMADAN heç vaxt <c>ServerVerified</c> olmur.
/// </para>
///
/// <para>
/// <b>LATCH (mandal):</b> sürüşmə bir dəfə həddi aşdısa, ölçmə «köhnəldi» deyə blok AVTOMATİK
/// götürülmür. Əks halda hücum çox ucuz olardı: saatı dəyiş → NTP trafikini blokla → ölçmə
/// köhnəlir → blok itir. Mandal YALNIZ TƏZƏ VƏ UĞURLU, hədd daxilində ölçmə ilə açılır.
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> bütün sahələr tək <c>lock</c> altındadır. <see cref="Read"/> UI
/// sapından, <see cref="Accept"/>/<see cref="RecordFailure"/> arxa fon işçisindən çağırılır.
/// Sahələri kilidsiz («volatile bəs edər») oxumaq bu layihədə artıq bir qüsur mənbəyi olub
/// (Y-21), ona görə burada parçalanmış oxu struktur olaraq mümkün deyil: <see cref="Read"/>
/// bütün qərarı BİR kilid altında verir.
/// </para>
/// </summary>
public sealed class NtpTimeSource : INtpTimeSource
{
    private readonly object _lock = new();
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<long> _ticks;

    private NtpSample? _sample;
    private double _sampleTtlSeconds = 1800;
    private double _maxDriftSeconds = 60;
    private double? _alarmDriftSeconds;
    private int _consecutiveFailures;

    /// <param name="utcNow">Test üçün — istehsalatda <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <param name="ticks">Test üçün — istehsalatda <see cref="Environment.TickCount64"/>.</param>
    public NtpTimeSource(Func<DateTimeOffset>? utcNow = null, Func<long>? ticks = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ticks = ticks ?? (() => Environment.TickCount64);
    }

    public NtpReading Read()
    {
        lock (_lock)
        {
            var fresh = FreshSampleLocked();
            var offset = fresh?.OffsetSeconds ?? 0.0;
            var now = _utcNow().AddSeconds(offset);

            TimeTrustLevel trust;
            if (_alarmDriftSeconds is not null) trust = TimeTrustLevel.Untrusted;
            else if (fresh is not null) trust = TimeTrustLevel.ServerVerified;
            else trust = TimeTrustLevel.MonotonicEstimate;

            // Mandal aktivdirsə ölçmə köhnəlsə belə SON PİS DƏYƏR qaytarılır — NTP-ni
            // bloklamaqla blokdan qurtulmaq mümkün olmasın.
            var drift = _alarmDriftSeconds ?? fresh?.OffsetSeconds;
            return new NtpReading(now, trust, drift);
        }
    }

    public NtpStatus Status
    {
        get
        {
            lock (_lock)
            {
                var sample = _sample;
                return new NtpStatus(
                    sample?.Server,
                    sample?.OffsetSeconds,
                    FreshSampleLocked() is not null,
                    _alarmDriftSeconds is not null,
                    _consecutiveFailures,
                    _maxDriftSeconds);
            }
        }
    }

    /// <summary>
    /// Uğurlu ölçməni qəbul edir. <c>true</c> qaytarır → sürüşmə həddi AŞILDI (çağıran
    /// <c>TIME_DRIFT_DETECTED</c> yazır və domen hadisəsi yayır).
    /// </summary>
    /// <returns>(<c>Exceeded</c>: hədd aşıldı, <c>Cleared</c>: mandal bu ölçmə ilə açıldı).</returns>
    public (bool Exceeded, bool Cleared) Accept(NtpSample sample, double maxDriftSeconds, double sampleTtlSeconds)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_lock)
        {
            _maxDriftSeconds = maxDriftSeconds;
            _sampleTtlSeconds = sampleTtlSeconds;
            _sample = sample;
            _consecutiveFailures = 0;

            var exceeded = Math.Abs(sample.OffsetSeconds) > maxDriftSeconds;
            var wasAlarmed = _alarmDriftSeconds is not null;
            // Mandal YALNIZ burada — təzə, uğurlu ölçmə ilə — açılır.
            _alarmDriftSeconds = exceeded ? sample.OffsetSeconds : null;
            return (exceeded, wasAlarmed && !exceeded);
        }
    }

    /// <summary>Bütün serverlər cavabsız qaldı. Mandal TOXUNULMUR (bax latch izahı).</summary>
    public int RecordFailure()
    {
        lock (_lock) return ++_consecutiveFailures;
    }

    /// <summary>Hədd/TTL Root parametrindən yeniləndi (ölçmə olmadan da tətbiq olunsun).</summary>
    public void UpdateLimits(double maxDriftSeconds, double sampleTtlSeconds)
    {
        lock (_lock)
        {
            _maxDriftSeconds = maxDriftSeconds;
            _sampleTtlSeconds = sampleTtlSeconds;
        }
    }

    private NtpSample? FreshSampleLocked()
    {
        var sample = _sample;
        if (sample is null) return null;
        var ageSeconds = (_ticks() - sample.MeasuredAtTicks) / 1000.0;
        return ageSeconds <= _sampleTtlSeconds ? sample : null;
    }
}
