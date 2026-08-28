using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace KompasOS.Core.Domain.Performance;

/// <summary>Vəzifə ayrılığı: qiymətləndirən özünü qiymətləndirə bilməz.</summary>
public sealed class SelfReviewNotAllowedException : InvalidOperationException
{
    public SelfReviewNotAllowedException(string message) : base(message) { }
}

/// <summary>
/// SPEC Faza 8 — Performans qiymətləndirməsi aqreqatı (Python <c>performance_review.py</c> köçürməsi).
/// <para>
/// <b>KPI dəsti Root konfiqurasiyalıdır</b> (<c>PERFORMANCE_REVIEW_KPI_CATALOG</c>). Aqreqat kodların
/// MƏNASINI tanımır, yalnız FORMATI (kod → 1-5 bal) və struktur qaydaları qoruyur.
/// </para>
/// <para>
/// <b>Likert şkalası (1-5) ROOT PARAMETRİ DEYİL:</b> ölçü vahididir. <see cref="OverallScore"/>
/// düsturu MIN/MAX-a riyazi bağlıdır — şkala dəyişsə köhnə xallar yeni ilə uyğunsuz qalardı.
/// </para>
/// <para>
/// <b>Təkrar göndəriş yeni sətir yaratmır (migrations/020):</b> <c>UNIQUE(tenant,employee,period)</c>.
/// <see cref="UpdateRatings"/> mövcud sətri yeniləyir. <see cref="OverallScore"/> BƏRPA yolunda
/// YENİDƏN HESABLANMIR — Root düsturu sonradan dəyişsə köhnə sətir köhnə hesablama ilə qalır.
/// </para>
/// </summary>
public sealed class PerformanceReview : AggregateRoot
{
    public const int KpiScoreMin = 1;
    public const int KpiScoreMax = 5;
    private static readonly Regex PeriodPattern =
        new(@"^\d{4}(-(0[1-9]|1[0-2]|Q[1-4]))?$", RegexOptions.Compiled);

    public PerformanceReview(
        Guid reviewId, Guid tenantId, Guid employeeId, Guid reviewerId,
        string period, IReadOnlyDictionary<string, int> ratings, string? notes,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        decimal? overallScore = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        // chk_review_not_self güzgüsü (metod YOX — struktur qaydası konstruktorda).
        if (employeeId == reviewerId)
            throw new SelfReviewNotAllowedException(
                "Qiymətləndirən özünü qiymətləndirə bilməz.");
        var cleanedPeriod = (period ?? string.Empty).Trim();
        if (!PeriodPattern.IsMatch(cleanedPeriod))
            throw new InvalidOperationException(
                "Dövr formatı düzgün deyil (gözlənilən: YYYY, YYYY-MM və ya YYYY-Qn).");
        var cleanedRatings = CleanRatings(ratings);
        if (cleanedRatings.Count == 0)
            throw new InvalidOperationException("Ən azı bir KPI qiymətləndirilməlidir.");

        Id = reviewId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        ReviewerId = reviewerId;
        Period = cleanedPeriod;
        Ratings = cleanedRatings;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        // BƏRPA yolunda hazır xal olduğu kimi saxlanılır (köhnə düsturla).
        OverallScore = overallScore ?? ComputeOverallScore(cleanedRatings);

        RecordEvent(new PerformanceReviewRecordedEvent(
            reviewId, tenantId, employeeId, reviewerId, cleanedPeriod, OverallScore, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid ReviewerId { get; private set; }
    public string Period { get; }
    public IReadOnlyDictionary<string, int> Ratings { get; private set; }
    public string? Notes { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public decimal OverallScore { get; private set; }

    /// <summary>Təkrar qiymətləndirmə — mövcud sətri yeniləyir. Reviewer da dəyişə bilər.</summary>
    public void UpdateRatings(Guid reviewerId, IReadOnlyDictionary<string, int> ratings,
        string? notes, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (EmployeeId == reviewerId)
            throw new SelfReviewNotAllowedException(
                "Qiymətləndirən özünü qiymətləndirə bilməz.");
        var cleaned = CleanRatings(ratings);
        if (cleaned.Count == 0)
            throw new InvalidOperationException("Ən azı bir KPI qiymətləndirilməlidir.");

        ReviewerId = reviewerId;
        Ratings = cleaned;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        OverallScore = ComputeOverallScore(cleaned);
        UpdatedAt = now;
    }

    private static Dictionary<string, int> CleanRatings(IReadOnlyDictionary<string, int> ratings)
    {
        var cleaned = new Dictionary<string, int>(StringComparer.Ordinal);
        if (ratings is null) return cleaned;
        foreach (var (rawCode, score) in ratings)
        {
            var code = (rawCode ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length == 0) continue;
            if (score < KpiScoreMin || score > KpiScoreMax)
                throw new InvalidOperationException(
                    $"KPI qiyməti {KpiScoreMin}-{KpiScoreMax} aralığında olmalıdır (KPI: {code}, dəyər: {score}).");
            cleaned[code] = score;
        }
        return cleaned;
    }

    /// <summary>Düstur: <c>(orta - MIN) / (MAX - MIN) * 100</c> — 1 bal → 0, 5 bal → 100.
    /// Çəkilər BƏRABƏRDİR (spesifikasiyada fərqli çəki yoxdur).</summary>
    private static decimal ComputeOverallScore(IReadOnlyDictionary<string, int> ratings)
    {
        var total = 0;
        foreach (var v in ratings.Values) total += v;
        var average = (decimal)total / ratings.Count;
        var span = (decimal)(KpiScoreMax - KpiScoreMin);
        var scaled = (average - KpiScoreMin) / span * 100m;
        return Math.Round(scaled, 2, MidpointRounding.AwayFromZero);
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record PerformanceReviewRecordedEvent(
    Guid ReviewId, Guid TenantId, Guid EmployeeId, Guid ReviewerId,
    string Period, decimal OverallScore, DateTimeOffset OccurredAt) : IDomainEvent;
