using System;

namespace KompasOS.Core.Domain.Vendor;

/// <summary>
/// SPEC bölmə 8 — Tenant-dan Vendor DB-yə göndərilən aqreqasiya edilmiş telemetriya.
/// <para>
/// <b>PII qadağa — kompilyasiya-vaxtı təminatı:</b> Bu tipin API səthində NƏ <c>Guid EmployeeId</c>,
/// nə <c>string FullName</c>, nə <c>string Phone</c>, nə <c>IEnumerable&lt;Employee&gt;</c> qəbul edən
/// konstruktor/metod YOXDUR. Yalnız <see cref="int"/> sayğaclar və <see cref="DateTimeOffset"/> pəncərəsi
/// qəbul edilir. Beləliklə "işçini yanlışlıqla vendor DB-yə göndərmək" fiziki olaraq mümkün deyil —
/// kod belə bir çağırış yazsa <see cref="VendorTelemetry"/>-nin heç bir üzvü onu qəbul etmir.
/// </para>
/// <para>
/// <b>Niyə employee list qəbul edilmir:</b> Vendor müştərinin işçi məlumatlarını ("kim") görməyə haqsızdır —
/// yalnız aqreqat rəqəmləri ("neçə") görə bilər. Müqavilə şərtidir, kod bunu STRUCTURAL olaraq təmin edir.
/// </para>
/// </summary>
public sealed class VendorTelemetry : AggregateRoot
{
    /// <summary>Bir telemetriya pəncərəsinin uzunluğunun aşağı həddi — 1 saatdan qısa pəncərə
    /// aqreqasiyanı mənasızlaşdırır (dəyər sayğaclarda 0/1-ə düşür və vendor tərəf trend qura bilmir).</summary>
    public static readonly TimeSpan MinPeriodLength = TimeSpan.FromHours(1);

    /// <summary>
    /// <b>QƏSDƏN İnt-only:</b> heç bir overload employee siyahısı, ad, PIN və s. qəbul etmir.
    /// Kompilyasiya vaxtında PII sızmasını qeyri-mümkün edir (bax tip başlığı).
    /// </summary>
    public VendorTelemetry(
        Guid telemetryId, Guid tenantId,
        DateTimeOffset periodStart, DateTimeOffset periodEnd,
        int dailyActiveUsers, int totalFinesIssued, int syncConflicts, int crashCount,
        string appVersion)
    {
        RequireUtc(periodStart, nameof(periodStart));
        RequireUtc(periodEnd, nameof(periodEnd));
        if (periodEnd - periodStart < MinPeriodLength)
            throw new InvalidOperationException(
                $"Telemetriya pəncərəsi minimum {MinPeriodLength.TotalHours} saat olmalıdır.");
        RequireNonNegative(dailyActiveUsers, nameof(dailyActiveUsers));
        RequireNonNegative(totalFinesIssued, nameof(totalFinesIssued));
        RequireNonNegative(syncConflicts, nameof(syncConflicts));
        RequireNonNegative(crashCount, nameof(crashCount));
        if (string.IsNullOrWhiteSpace(appVersion))
            throw new InvalidOperationException("Tətbiq versiyası boş ola bilməz.");

        Id = telemetryId;
        TenantId = tenantId;
        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
        DailyActiveUsers = dailyActiveUsers;
        TotalFinesIssued = totalFinesIssued;
        SyncConflicts = syncConflicts;
        CrashCount = crashCount;
        AppVersion = appVersion;

        RecordEvent(new VendorTelemetryReportedEvent(Id, TenantId, periodEnd));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public DateTimeOffset PeriodStart { get; }
    public DateTimeOffset PeriodEnd { get; }
    public int DailyActiveUsers { get; }
    public int TotalFinesIssued { get; }
    public int SyncConflicts { get; }
    public int CrashCount { get; }
    public string AppVersion { get; }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }

    private static void RequireNonNegative(int value, string field)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(field, "Sayğac mənfi ola bilməz.");
    }
}

public sealed record VendorTelemetryReportedEvent(
    Guid TelemetryId, Guid TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
