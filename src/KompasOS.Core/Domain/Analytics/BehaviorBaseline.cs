using System;

namespace KompasOS.Core.Domain.Analytics;

/// <summary>
/// SPEC Faza 5 #8 — Bir işçinin davranış baz xətti (son N günün orta giriş dəqiqəsi).
/// Python <c>value_objects/behavior_signals.py::BehaviorBaseline</c> köçürməsi.
/// <para><b>Sadə dəyər daşıyıcısı:</b> aqreqat DEYİL — vaxt-möhürünü qoruyur amma hadisə yaymır
/// (gecəlik iş bütün qeydləri toplu şəkildə upsert edir; hadisə yaysaydı hər gecə yüz min
/// hadisə çıxardı).</para>
/// </summary>
public sealed class BehaviorBaseline
{
    /// <summary>Bir sutkanın maksimum dəqiqəsi (00:00–23:59) — sərhəd yoxlaması üçün.</summary>
    public const int MaxCheckinMinutes = 24 * 60;

    public BehaviorBaseline(
        Guid tenantId, Guid employeeId,
        double avgCheckinMinutes, double stddevMinutes, int sampleSize,
        DateTimeOffset lastCalculatedAt)
    {
        if (avgCheckinMinutes < 0 || avgCheckinMinutes >= MaxCheckinMinutes)
            throw new ArgumentOutOfRangeException(nameof(avgCheckinMinutes),
                $"Orta giriş dəqiqəsi 0-{MaxCheckinMinutes} aralığında olmalıdır.");
        if (stddevMinutes < 0)
            throw new ArgumentOutOfRangeException(nameof(stddevMinutes),
                "Standart kənarlaşma mənfi ola bilməz.");
        if (sampleSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleSize),
                "Nümunə həcmi müsbət olmalıdır — sıfır nümunə baz xətti mənasızdır.");
        if (lastCalculatedAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("UTC ofsetlə verilməlidir.", nameof(lastCalculatedAt));

        TenantId = tenantId;
        EmployeeId = employeeId;
        AvgCheckinMinutes = Math.Round(avgCheckinMinutes, 2);
        StddevMinutes = Math.Round(stddevMinutes, 2);
        SampleSize = sampleSize;
        LastCalculatedAt = lastCalculatedAt;
    }

    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public double AvgCheckinMinutes { get; }
    public double StddevMinutes { get; }
    public int SampleSize { get; }
    public DateTimeOffset LastCalculatedAt { get; }
}

/// <summary>
/// Bir işçinin bir günkü giriş anı — hesablama girişi.
/// <see cref="CheckedInAtUtc"/> vaxtı UTC-də verilir; dəqiqə hesabı üçün mağaza yerli zonasına
/// istifadəçi (Infrastructure) çevirir və <see cref="LocalMinutesSinceMidnight"/>-i doldurur.
/// </summary>
public sealed record CheckInObservation(
    Guid EmployeeId,
    Guid? StoreId,
    DateTimeOffset CheckedInAtUtc,
    double LocalMinutesSinceMidnight);
