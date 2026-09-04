using System;
using KompasOS.Core.Domain.Shifts;

namespace KompasOS.Core.Domain.OpenShifts;

/// <summary>SPEC Faza 6 — <c>open_shift_postings.status</c> DB CHECK ilə eyni.</summary>
public enum OpenShiftStatus
{
    Open = 0,
    Claimed = 1,
    Cancelled = 2,
}

public static class OpenShiftStatusExtensions
{
    /// <summary>OP-4-dən sonra yalnız Cancelled TERMİNALDIR — Claimed sətir Release ilə Open-a qayıda bilər.</summary>
    public static bool IsFinal(this OpenShiftStatus s) => s == OpenShiftStatus.Cancelled;
    /// <summary>Bazarda görünürmü — Open olmayan hər şey.</summary>
    public static bool IsDecided(this OpenShiftStatus s) => s != OpenShiftStatus.Open;
}

/// <summary>Elanın DOLDURULMAMIŞ slotu: mağaza + tarix + iş rejimi şablonu.
/// DB <c>uq_open_shift_one_open_per_slot</c>-un domen tərəfi.</summary>
public readonly record struct OpenShiftSlot(Guid StoreId, DateOnly ShiftDate, Guid WorkModeId);

/// <summary>
/// SPEC Faza 6 — Açıq növbə elanı (Python <c>open_shift.py</c> köçürməsi).
/// <para>
/// <b>Shift Swap DEYİL:</b> admin doldurulmamış slot elan edir, «kim?» sualı açıq qalır —
/// ilk basan cavab verir. Təsdiq mərhələsi YOXDUR. <see cref="ShiftSwapRequest"/> ilə birləşdirilmir
/// — status-lar paylaşılsaydı «təsdiq gözləyən açıq növbə» kimi mənasız vəziyyət yaranardı.
/// </para>
/// <para>
/// <b>"İlk basan qazanır" yarışı burada TAM həll olunmur:</b> <see cref="Claim"/> yalnız
/// artıq qazanılmış nəticəni obyektə yazır; həqiqi qapı DB tərəfindəki şərti
/// <c>UPDATE ... WHERE status = 'OPEN'</c>-dur (CLAUDE.md §5 — struktur zəmanət İKİ yerdə).
/// </para>
/// <para>
/// <b>OP-4: Release var, Claimed → Open geri keçidi:</b> tutulmuş növbəni tutan işçi ÖZÜ
/// və ya <c>can_manage_shifts</c> sahibi (səlahiyyət yoxlaması UseCase qatındadır) səbəblə
/// bazara qaytarır. <see cref="Cancelled"/> TERMİNAL qalır — ləğv edilmiş elanı yenidən açmaq
/// YENİ elandır (yeni sətir).
/// </para>
/// </summary>
public sealed class OpenShiftPosting : AggregateRoot
{
    /// <summary>Ləğv/geri buraxma səbəbi minimum — Shift qərarı ilə eyni mənbədən.</summary>
    public const int MinDecisionReasonLength = ShiftSwapRequest.MinDecisionReasonLength;

    /// <summary>Avtomatik müddət bitməsi izahı — SABİT mətn, ekran onu tanıyıb lokallaşdıra bilməli.</summary>
    public const string ExpiredCancelReason = "Tarixi keçdiyi üçün avtomatik bağlandı";

    public OpenShiftPosting(
        Guid postingId, Guid tenantId, OpenShiftSlot slot,
        Guid? postedBy, DateTimeOffset createdAt)
    {
        RequireUtc(createdAt, nameof(createdAt));
        Id = postingId;
        TenantId = tenantId;
        Slot = slot;
        PostedBy = postedBy;
        CreatedAt = createdAt;
        Status = OpenShiftStatus.Open;

        // posted_by = null yalnız BƏRPA yolunda mümkündür (bax şərh); yeni elanda dolu olur.
        if (postedBy is Guid poster)
            RecordEvent(new OpenShiftPostedEvent(
                postingId, tenantId, slot.StoreId, slot.ShiftDate, slot.WorkModeId, poster, createdAt));
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>ShiftSwapRequest.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Vəziyyət metodlarından KEÇMİR:</b> <see cref="Claim"/> «elanı açan onu özü tuta bilməz»
    /// yoxlamasına, <see cref="Cancel"/> isə səbəb uzunluğuna ilişərdi — halbuki bunlar YAZMA
    /// qaydalarıdır, artıq mövcud sətri OXUMAĞIN şərti deyil. Konstruktorun yazdığı
    /// <c>OpenShiftPostedEvent</c> <see cref="AggregateRoot.DiscardEvents"/> ilə atılır.
    /// </para>
    /// </summary>
    public static OpenShiftPosting Reconstitute(
        Guid postingId, Guid tenantId, OpenShiftSlot slot, Guid? postedBy, DateTimeOffset createdAt,
        OpenShiftStatus status, Guid? claimedBy, DateTimeOffset? claimedAt,
        Guid? cancelledBy, DateTimeOffset? cancelledAt, string? cancelReason)
    {
        var posting = new OpenShiftPosting(postingId, tenantId, slot, postedBy, createdAt);
        posting.DiscardEvents();
        posting.Status = status;
        posting.ClaimedBy = claimedBy;
        posting.ClaimedAt = claimedAt;
        posting.CancelledBy = cancelledBy;
        posting.CancelledAt = cancelledAt;
        posting.CancelReason = cancelReason;
        return posting;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public OpenShiftSlot Slot { get; }
    /// <summary>DB `ON DELETE SET NULL` — elanı açanın qeydi silinsə elan qalır, sadəcə sahibsiz.</summary>
    public Guid? PostedBy { get; }
    public DateTimeOffset CreatedAt { get; }

    public OpenShiftStatus Status { get; private set; }
    public Guid? ClaimedBy { get; private set; }
    public DateTimeOffset? ClaimedAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }

    public DateOnly ShiftDate => Slot.ShiftDate;
    public Guid StoreId => Slot.StoreId;
    public Guid WorkModeId => Slot.WorkModeId;
    public bool IsOpen => Status == OpenShiftStatus.Open;

    // ─────────────────────────── CLAIM ─────────────────────────── //

    /// <summary>«Bu Növbəni Götür» — ilk basan qazanır (yarışın həqiqi qapağı DB-də).</summary>
    public void Claim(Guid employeeId, DateTimeOffset claimedAt)
    {
        RequireUtc(claimedAt, nameof(claimedAt));
        if (Status != OpenShiftStatus.Open)
            throw new InvalidOperationException(
                $"«{Status}» statusundakı elan tutula bilməz — bu növbəni artıq başqası götürüb.");
        if (employeeId == PostedBy)
            // Vəzifə ayrılığı: elanı açan onu özü tuta bilməz.
            throw new InvalidOperationException(
                "Elanı açan şəxs onu özü tuta bilməz.");

        Status = OpenShiftStatus.Claimed;
        ClaimedBy = employeeId;
        ClaimedAt = claimedAt;
        RecordEvent(new OpenShiftClaimedEvent(
            Id, TenantId, employeeId, Slot.StoreId, Slot.ShiftDate, claimedAt));
    }

    // ─────────────────────────── RELEASE (OP-4) ─────────────────────────── //

    /// <summary>Tutulmuş növbə bazara qaytarılır — <c>Claimed → Open</c>. Səbəb MƏCBURİDİR.
    /// Səlahiyyət UseCase qatında yoxlanılır (aqreqat işçi entity-sini tanımır).</summary>
    public void Release(Guid releasedBy, DateTimeOffset releasedAt, string reason)
    {
        RequireUtc(releasedAt, nameof(releasedAt));
        if (Status != OpenShiftStatus.Claimed)
            throw new InvalidOperationException(
                $"«{Status}» statusundakı elan geri buraxıla bilməz.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Geri buraxma səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");

        Status = OpenShiftStatus.Open;
        // Tutma sahələri TƏMİZLƏNİR — invariant `chk_open_shift_claim` tələb edir.
        // Kim tutub geri verdiyi audit sətrindədir.
        ClaimedBy = null;
        ClaimedAt = null;
        RecordEvent(new OpenShiftReleasedEvent(
            Id, TenantId, releasedBy, Slot.StoreId, Slot.ShiftDate, cleaned, releasedAt));
    }

    // ─────────────────────────── EXPIRE (planlaşdırılmış) ─────────────────────────── //

    /// <summary>Tarixi KEÇMİŞ açıq elanı bağlayır. Qərarı insan vermir → <see cref="CancelledBy"/> null qalır.</summary>
    public bool Expire(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status != OpenShiftStatus.Open) return false;
        // Bugünkü slot səhər hələ tutula bilər — gün BİTMƏMİŞ bağlanmır.
        if (Slot.ShiftDate >= DateOnly.FromDateTime(now.UtcDateTime)) return false;

        Status = OpenShiftStatus.Cancelled;
        CancelledBy = null;
        CancelledAt = now;
        CancelReason = ExpiredCancelReason;
        return true;
    }

    // ─────────────────────────── CANCEL (admin qərarı) ─────────────────────────── //

    public void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string reason)
    {
        RequireUtc(cancelledAt, nameof(cancelledAt));
        if (Status != OpenShiftStatus.Open)
            throw new InvalidOperationException(
                $"«{Status}» statusundakı elan ləğv edilə bilməz.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Ləğv səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");

        Status = OpenShiftStatus.Cancelled;
        CancelledBy = cancelledBy;
        CancelledAt = cancelledAt;
        CancelReason = cleaned;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record OpenShiftPostedEvent(
    Guid PostingId, Guid TenantId, Guid StoreId, DateOnly ShiftDate, Guid WorkModeId,
    Guid PostedBy, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OpenShiftClaimedEvent(
    Guid PostingId, Guid TenantId, Guid EmployeeId,
    Guid StoreId, DateOnly ShiftDate, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record OpenShiftReleasedEvent(
    Guid PostingId, Guid TenantId, Guid ReleasedBy,
    Guid StoreId, DateOnly ShiftDate, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;
