using System;

namespace KompasOS.Core.Domain.Fines;

// ─────────────────────────────────────────────────────────────────────────────
// Cərimə etirazı aqreqatı (Python `entities/appeal.py` köçürməsi).
// SPEC bölmə 4 — ETİRAZ MEXANİZMİ:
//     «İşçi hər cərimə/override-a qarşı 72 saat ərzində etiraz göndərə bilər.
//      Etiraz HR_Admin-ə düşür, qərar audit-lənir, cərimə ləğv/azaldıla bilər,
//      amma orijinal qeyd heç vaxt silinmir.»
//
// ETİRAZ NİYƏ AYRI AQREQATDIR
//   1. Etirazın öz həyat dövrü var (PENDING → APPROVED/REJECTED/EXPIRED) və o,
//      cərimənin dövrü ilə üst-üstə düşmür — cərimə PUBLISHED qalır, etiraz
//      isə qərar alır.
//   2. Qərar VERƏN (HR_Admin) cəriməni YARADANDAN (kamera) fərqlidir.
//
// `EXPIRED` NİYƏ VAR — VƏ NİYƏ SON SÖZ DEYİL (M-6)
//   Pəncərə bağlananda cavabsız qalmış etiraz sükutla itmir. LAKIN `EXPIRED`
//   «rədd edildi» demək deyil: 72 saat İŞÇİNİN GÖNDƏRMƏ hüququdur, HR-ın cavab
//   vermə borcunun müddəti deyil. Ona görə müddəti bitmiş etiraz da qərar ala
//   bilir: <see cref="Approve"/> və <see cref="Reject"/> həm PENDING, həm
//   EXPIRED vəziyyətindən işləyir.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>İşçinin bir cəriməyə qarşı etirazı.</summary>
public sealed class FineAppeal : AggregateRoot
{
    /// <summary><c>fine_appeals.reason</c> — DB <c>CHECK (char_length(trim(reason)) &gt;= 10)</c>.</summary>
    public const int MinAppealReasonLength = 10;

    /// <summary>Qərar izahı — cərimə ləğvi ilə eyni minimum.</summary>
    public const int MinDecisionNoteLength = 10;

    /// <summary><see cref="IsOverdue"/> üçün fallback SLA. Həqiqi mənbə tenant-ın
    /// <see cref="KompasOS.Core.Domain.Policies.SystemLimitKey.FineAppealWindowHours"/>
    /// limitidir — <see cref="Fine.DefaultAppealWindowHours"/>-dan İDXAL EDİLMİR
    /// ki, Appeal aqreqatı Fine aqreqatından asılı qalmasın.</summary>
    public const int MinAppealSlaHours = 72;

    public FineAppeal(
        Guid appealId,
        Guid tenantId,
        Guid fineId,
        Guid employeeId,
        string reason,
        DateTimeOffset createdAt,
        AppealStatus status = AppealStatus.Pending,
        string? documentReference = null,
        bool emitCreatedEvent = true)
    {
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinAppealReasonLength)
            throw new DomainRuleException($"Etiraz səbəbi minimum {MinAppealReasonLength} simvol olmalıdır.");

        Id = appealId;
        TenantId = tenantId;
        FineId = fineId;
        EmployeeId = employeeId;
        Reason = cleaned;
        Status = status;
        CreatedAt = createdAt;
        DocumentReference = CleanReference(documentReference);

        if (emitCreatedEvent && status is AppealStatus.Pending)
            RecordEvent(new FineAppealSubmittedEvent(appealId, fineId, employeeId, cleaned, tenantId, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid FineId { get; }
    public Guid EmployeeId { get; }
    public string Reason { get; }
    public AppealStatus Status { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public string? DecisionNote { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Qərarın nəticəsində müəyyən edilmiş yeni məbləğ (qismən ləğv).
    /// <c>null</c>: qərar hələ verilməyib və ya tam ləğv.</summary>
    public ValueObjects.Money? NewAmount { get; private set; }

    /// <summary>İşçinin etiraza əlavə etdiyi sənədin ISTINADI (UX-4). Format:
    /// <c>GOOGLE_DRIVE:&lt;connection_id&gt;:&lt;file_id&gt;</c>. Fayl özü Drive-dadır;
    /// aqreqat yalnız «hansı sənəd?» sualına cavab verir. Kioskda seçilən fayl
    /// dərhal Drive-a getmir — yükləmə növbəsindən keçir, istinad
    /// <see cref="AttachDocument"/> ilə sonradan yazılır.</summary>
    public string? DocumentReference { get; private set; }

    public DateTimeOffset CreatedAt { get; }

    public bool HasDocument => DocumentReference is not null;

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <see cref="Fine.Reconstitute"/> ilə eyni naxış.
    /// <para>
    /// <b>Vəziyyət maşınından KEÇMİR:</b> saxlanılmış sətir qərarını artıq alıb.
    /// <see cref="Approve"/>/<see cref="Reject"/> təkrar icra edilsəydi hər oxunuşda
    /// «işçi öz etirazına qərar verə bilməz» kimi qaydalar yenidən yoxlanardı və keçmişdə
    /// yazılmış sətir bugünkü qaydaya görə oxuna bilməzdi. Konstruktor
    /// <c>emitCreatedEvent: false</c> ilə çağırılır — <see cref="FineAppealSubmittedEvent"/>
    /// YALNIZ işçi etirazı göndərdiyi anda yayılır, hər oxunuşda yox.
    /// </para>
    /// </summary>
    public static FineAppeal Reconstitute(
        Guid appealId,
        Guid tenantId,
        Guid fineId,
        Guid employeeId,
        string reason,
        DateTimeOffset createdAt,
        AppealStatus status,
        Guid? decidedBy,
        string? decisionNote,
        DateTimeOffset? decidedAt,
        ValueObjects.Money? newAmount,
        string? documentReference)
    {
        var appeal = new FineAppeal(
            appealId, tenantId, fineId, employeeId, reason, createdAt,
            status, documentReference, emitCreatedEvent: false)
        {
            DecidedBy = decidedBy,
            DecisionNote = decisionNote,
            DecidedAt = decidedAt,
            NewAmount = newAmount,
        };
        return appeal;
    }

    /// <summary>Yüklənmiş sənədin istinadını yazır — növbə bitdikdə çağırılır (UX-4).
    /// QƏRAR VERİLMİŞ etirazda da icazəlidir — QƏSDƏN: bu, iş qərarı deyil,
    /// infrastruktur tamamlanmasıdır və mübahisə halında sənəd lazım olacaq.</summary>
    /// <returns>İstinad DƏYİŞDİmi. <c>false</c> = eyni dəyər artıq yazılıb.</returns>
    public bool AttachDocument(string documentReference)
    {
        var cleaned = CleanReference(documentReference)
            ?? throw new DomainRuleException("Sənəd istinadı boş ola bilməz.");
        if (cleaned == DocumentReference)
            return false;
        DocumentReference = cleaned;
        return true;
    }

    /// <summary>Etiraz qəbul edildi — cərimə ləğv və ya azaldılır.
    /// Cəriməyə faktiki toxunuş use case-dədir; etiraz aqreqatı Fine-ı birbaşa
    /// dəyişmir, çünki ikisi ayrı tranzaksiya obyektləridir.</summary>
    public void Approve(Guid decidedBy, DateTimeOffset decidedAt, string note, ValueObjects.Money? newAmount = null)
    {
        RequireDecidable();
        RequireNote(note);
        if (decidedBy == EmployeeId)
            throw new DomainRuleException("İşçi öz etirazına özü qərar verə bilməz.");

        Status = AppealStatus.Approved;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionNote = note.Trim();
        NewAmount = newAmount;
        RecordEvent(new FineAppealDecidedEvent(
            Id, FineId, EmployeeId, TenantId, decidedBy, Approved: true, DecisionNote, newAmount, decidedAt));
    }

    /// <summary>Etiraz rədd edildi — cərimə olduğu kimi qalır.
    /// İzah məcburidir (min. 10 simvol): işçi nəyə görə rədd edildiyini bilməlidir.</summary>
    public void Reject(Guid decidedBy, DateTimeOffset decidedAt, string note)
    {
        RequireDecidable();
        RequireNote(note);
        if (decidedBy == EmployeeId)
            throw new DomainRuleException("İşçi öz etirazına özü qərar verə bilməz.");

        Status = AppealStatus.Rejected;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionNote = note.Trim();
        RecordEvent(new FineAppealDecidedEvent(
            Id, FineId, EmployeeId, TenantId, decidedBy, Approved: false, DecisionNote, null, decidedAt));
    }

    /// <summary>Cavabsız qalmış etirazı bağlayır (planlaşdırılmış iş).</summary>
    /// <returns>Vəziyyət dəyişdisə <c>true</c>.</returns>
    public bool Expire(DateTimeOffset now)
    {
        if (!Status.IsOpen()) return false;
        Status = AppealStatus.Expired;
        DecidedAt = now;
        return true;
    }

    /// <summary>Neçə saatdır cavab gözləyir — SLA göstəricisi.</summary>
    public double AgeHours(DateTimeOffset now) => (now - CreatedAt).TotalHours;

    /// <summary>SLA aşılıbmı — HR inbox-unda vurğulanır. Şərt <see cref="AppealStatus.IsOpen"/>
    /// deyil, <c>!IsDecided()</c> (M-6): <see cref="AppealStatus.Expired"/> sətir də
    /// gecikmiş sayılır — onu «gecikməyib» kimi işarələmək inbox-un ən vacib
    /// sətirlərini vurğusuz qoyardı.</summary>
    public bool IsOverdue(DateTimeOffset now, int slaHours = MinAppealSlaHours)
        => !Status.IsDecided() && CreatedAt.AddHours(slaHours) < now;

    /// <summary>Qərar YALNIZ verilməmiş etiraza (PENDING və ya EXPIRED) verilə bilər.
    /// APPROVED/REJECTED üstündən yazmaq audit izini bulandırardı.</summary>
    private void RequireDecidable()
    {
        if (Status.IsDecided())
            throw new DomainRuleException("Bu etiraz artıq qərar alıb.");
    }

    private static void RequireNote(string note)
    {
        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionNoteLength)
            throw new DomainRuleException($"Qərar izahı minimum {MinDecisionNoteLength} simvol olmalıdır.");
    }

    /// <summary>Boş/yalnız-boşluqlu istinadı <c>null</c>-a çevirir (UX-4).</summary>
    private static string? CleanReference(string? value)
    {
        if (value is null) return null;
        var cleaned = value.Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}

/// <summary>
/// Etiraza qərar verildi. <b>Niyə ayrıca hadisə (canlı QA, 2026-09-27):</b> qəbul yalnız
/// <see cref="FineReversedEvent"/> ilə görünürdü, RƏDD isə heç bir iz buraxmırdı — işçi
/// etirazının rədd edildiyini və səbəbini heç yerdən öyrənə bilmirdi. İzah (<paramref name="Note"/>)
/// məhz işçi üçündür (<c>MinDecisionNoteLength</c>).
/// </summary>
public sealed record FineAppealDecidedEvent(
    Guid AppealId,
    Guid FineId,
    Guid EmployeeId,
    Guid TenantId,
    Guid DecidedBy,
    bool Approved,
    string Note,
    ValueObjects.Money? NewAmount,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Etiraz göndərildi — audit üçün.</summary>
public sealed record FineAppealSubmittedEvent(
    Guid AppealId,
    Guid FineId,
    Guid EmployeeId,
    string Reason,
    Guid TenantId,
    DateTimeOffset OccurredAt) : IDomainEvent;
