using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.Fines;

// ─────────────────────────────────────────────────────────────────────────────
// Cərimə aqreqatı — SPEC bölmə 4, 6 (Python `entities/fine.py` köçürməsi).
//
// DƏYİŞMƏZLİK QAYDASI (bölmə 4): «orijinal qeyd heç vaxt silinmir (yalnız
// «REVERSED» statusu əlavə olunur)».
//
// İKİ MƏRHƏLƏLİ GÖRÜNMƏ (migration 003) — cərimə YARADILDIĞI AN işçiyə
// GÖRÜNMÜR:
//     PENDING_REVIEW → (Aylıq İcmal, «Bütün Filiallara Göndər») → PUBLISHED
//                    → (etiraz və ya idarə qərarı)              → REVERSED / REDUCED
//
// 72 SAAT `published_at`-DAN HESABLANIR (ƏN VACİB DETAL): cərimə həftələrlə
// icmalda qala bilər. Sayğac yaradılışdan başlasaydı, işçi cəriməni GÖRMƏMİŞ
// onun etiraz müddəti bitə bilərdi — həm ədalətsizlik, həm hüquqi risk. Ona
// görə pəncərə <see cref="Publish"/> anında açılır.
//
// EXPORT KİLİDİ (bölmə 6, HÜQUQİ RİSK) — DÖRD ŞƏRT (bax <see cref="IsExportable"/>):
//   (a) status <see cref="FineStatus.Published"/> və ya
//       <see cref="FineStatus.Reduced"/>,
//   (b) etiraz pəncərəsi bağlıdır,
//   (c) əvvəllər export olunmayıb,
//   (d) qərarsız etirazı yoxdur.
//
// DÖRDÜNCÜ ŞƏRT NİYƏ (M-6): əvvəl üç şərt vardı və HR baxmayanda 72-ci saatda
// pəncərənin bağlanması cəriməni export-a AÇIRDI — pul kəsilirdi, etiraza isə
// heç vaxt baxılmırdı. HR-ın süstlüyü işçinin cibindən ödənə bilməz.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Cərimə aqreqatı.</summary>
public sealed class Fine : AggregateRoot
{
    /// <summary>Etiraz pəncərəsi fallback-ı (saat). Həqiqi mənbə tenant-ın
    /// <see cref="KompasOS.Core.Domain.Policies.SystemLimitKey.FineAppealWindowHours"/>
    /// limitidir — bu sabit yalnız `Publish` çağırılarkən limit ötürülmədikdə
    /// dövrəyə düşür.</summary>
    public const int DefaultAppealWindowHours = 72;

    /// <summary>Ləğv səbəbinin minimum uzunluğu (SPEC bölmə 4). Fallback deyil —
    /// «Root parametri deyil»: qısa səbəb sükutla təsdiq kimi işləyərdi, ona
    /// görə Root onu 0-a endirə bilməməlidir.</summary>
    public const int MinReversalReasonLength = 10;

    private Fine(
        Guid id,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        FineSource source,
        Money amount,
        DateTimeOffset issuedAt,
        int appealWindowHours,
        Guid? fineTypeId,
        Guid? leaveRequestId,
        Guid? issuedBy,
        string? photoEvidenceUrl,
        Guid? idempotencyKey,
        Guid? attendanceRecordId)
    {
        Id = id;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        Source = source;
        Amount = amount;
        OriginalAmount = amount;
        IssuedAt = issuedAt;
        AppealWindowHours = appealWindowHours;
        FineTypeId = fineTypeId;
        LeaveRequestId = leaveRequestId;
        IssuedBy = issuedBy;
        PhotoEvidenceUrl = photoEvidenceUrl;
        IdempotencyKey = idempotencyKey;
        AttendanceRecordId = attendanceRecordId;
        Status = FineStatus.PendingReview;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public FineSource Source { get; }

    /// <summary>Cari məbləğ. `Reverse` tam ləğv edərsə <see cref="Money.Zero"/>-ya düşür.</summary>
    public Money Amount { get; private set; }

    /// <summary>Yaradılış anındakı orijinal məbləğ — mübahisə halında sübut kimi əbədi saxlanılır (bölmə 4).</summary>
    public Money OriginalAmount { get; }

    public DateTimeOffset IssuedAt { get; }
    public int AppealWindowHours { get; private set; }
    public Guid? FineTypeId { get; }
    public Guid? LeaveRequestId { get; }
    public Guid? IssuedBy { get; }
    public string? PhotoEvidenceUrl { get; }

    /// <summary>
    /// <see cref="FineSource.AutoLateArrival"/> cəriməsinin bağlandığı davamiyyət sətri
    /// (<c>attendance_records.id</c>). Digər mənbələrdə <c>null</c>-dur.
    /// <para>
    /// <b>Niyə <see cref="LeaveRequestId"/>-dən ayrı sahə:</b> işə gecikmə icazə sorğusuna
    /// DEYİL, davamiyyət qeydinə bağlanır. Bir sütun iki cədvələ FK ola bilmədiyi üçün
    /// birləşdirmə DB tərəfdə də mümkün deyil — bax
    /// <c>installer/migrations/001-late-arrival-fine.sql</c>.
    /// </para>
    /// </summary>
    public Guid? AttendanceRecordId { get; }

    /// <summary>D7 audit tapıntısı — İKİQAT GÖNDƏRİŞ ZƏMANƏTİNİN DB YARISI.
    /// GUI FORMA AÇILANDA bir dəfə yaradılır (hər klikdə YOX), DB-də qismən
    /// unikal indeks eyni açarla ikinci sətri rədd edir.</summary>
    public Guid? IdempotencyKey { get; }

    public FineStatus Status { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public string? ReviewDecisionReason { get; private set; }
    public DateTimeOffset? AppealWindowClosesAt { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public DateTimeOffset? ReversedAt { get; private set; }
    public string? ReversalReason { get; private set; }
    public string? ExportedPeriod { get; private set; }

    /// <summary>Hansı Aylıq İcmal partiyasında qərar verildi (SEC-8 audit tapıntısı).
    /// Saga kompensasiyası ilə silinən cərimədə <c>null</c>-dur — o, TOPLU nəşrin hissəsi deyil.</summary>
    public Guid? ReviewBatchId { get; private set; }

    /// <summary>«Bu cəriməyə qərar verilməmiş etiraz varmı» — <c>fine_appeals.status</c>-un
    /// TÖRƏMƏSİDİR. Ayrıca sütun kimi saxlamaq iki mənbə yaradardı; SQL-də
    /// <c>EXISTS(...)</c> ilə hesablanır, burada yalnız yaddaşda saxlanılır.</summary>
    public bool HasOpenAppeal { get; private set; }

    /// <summary>Yeni cərimə yaratmaq — bütün mənbəyə-bağlı validasiyaları icra edir.</summary>
    public static Fine Issue(
        Guid fineId,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        FineSource source,
        Money amount,
        DateTimeOffset issuedAt,
        int appealWindowHours = DefaultAppealWindowHours,
        Guid? fineTypeId = null,
        Guid? leaveRequestId = null,
        Guid? issuedBy = null,
        string? photoEvidenceUrl = null,
        Guid? idempotencyKey = null,
        Guid? attendanceRecordId = null)
    {
        if (amount.IsNegative)
            throw new DomainRuleException("Cərimə məbləği mənfi ola bilməz.");

        // Mənbəyə görə məcburi sahələr (DB CHECK-ləri ilə eyni — CLAUDE.md §5).
        // Hər avtomatik mənbə ÖZ mənbə sətrinə bağlanmalıdır: auditdə "bu pul haradan
        // kəsildi?" sualı sxemadan cavablanmalıdır.
        switch (source)
        {
            case FineSource.ManualCamera:
                if (fineTypeId is null)
                    throw new DomainRuleException(
                        "Manual cərimə üçün Cərimə Növü seçilməlidir — operator sərbəst məbləğ təyin edə bilməz (anti-fraud, bölmə 4).");
                if (string.IsNullOrWhiteSpace(photoEvidenceUrl))
                    throw new DomainRuleException("Manual cərimə üçün foto sübutu MƏCBURİDİR (bölmə 4).");
                if (issuedBy is null)
                    throw new DomainRuleException("Manual cərimə üçün operator ID məcburidir.");
                break;

            case FineSource.AutoLateArrival:
                // Yeni mənbə. Mövcud AUTO_DELAY qaydasına TOXUNULMUR — bu, AYRI budaqdır.
                if (attendanceRecordId is null)
                    throw new DomainRuleException(
                        "AUTO_LATE_ARRIVAL cəriməsi bir davamiyyət qeydinə bağlanmalıdır.");
                break;

            default:
                if (leaveRequestId is null)
                    throw new DomainRuleException("AUTO_DELAY cəriməsi bir icazə sorğusuna bağlanmalıdır.");
                break;
        }

        var fine = new Fine(
            fineId, tenantId, employeeId, storeId, source, amount, issuedAt,
            appealWindowHours, fineTypeId, leaveRequestId, issuedBy,
            photoEvidenceUrl, idempotencyKey, attendanceRecordId);

        fine.RecordEvent(new FineIssuedEvent(fineId, employeeId, storeId, source, amount, tenantId, issuedBy, issuedAt));
        return fine;
    }

    /// <summary>
    /// DB sətrindən aqreqatı BƏRPA edir — <see cref="Issue"/>-dan FƏRQLİ: mənbəyə-bağlı
    /// validasiyalar (foto sübutu, cərimə növü s.) BURADA TƏTBİQ OLUNMUR, çünki sətir artıq
    /// keçmişdə DB-ə yazılıb və bu, YENİ biznes qərarı DEYİL. Ona görə <c>RecordEvent</c>
    /// ÇAĞIRILMIR — hadisələr yalnız YENİ baş verən hadisələr üçündür (Save→Dispatch axını
    /// bərpa yolunda YOXDUR, <c>CollectEvents()</c> bərpa edilmiş obyektdə boş qayıdır).
    /// </summary>
    /// <param name="amount">DB-dəki CARİ məbləğ. <see cref="OriginalAmount"/> bu dəyərə
    /// bərabər olur, çünki <c>fines</c> cədvəlində ayrıca <c>original_amount</c> sütunu
    /// YOXDUR (Infrastructure qatının sənədləşdirdiyi qərar, bax
    /// <c>SupabaseFineRepository</c> başlığı) — azaldılmış/ləğv edilmiş cərimənin orijinal
    /// məbləği bərpa zamanı artıq bərpa OLUNA BİLMİR, yalnız YENİ yaradılan obyektdə mövcuddur.</param>
    /// <param name="appealWindowClosesAt">Cədvəldə saxlanılan NƏTİCƏ — bərpa edilmiş obyekt
    /// <see cref="DefaultAppealWindowHours"/> ilə "doğulur", lakin bunun təsiri yoxdur, çünki
    /// bu sahə bərpadan SONRA birbaşa DB dəyəri ilə əvəz olunur (<c>appeal_window_hours</c>
    /// sütunu da cədvəldə yoxdur).</param>
    public static Fine Reconstitute(
        Guid id,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        FineSource source,
        Money amount,
        DateTimeOffset issuedAt,
        Guid? fineTypeId,
        Guid? leaveRequestId,
        Guid? issuedBy,
        string? photoEvidenceUrl,
        Guid? idempotencyKey,
        FineStatus status,
        DateTimeOffset? publishedAt,
        Guid? reviewedBy,
        string? reviewDecisionReason,
        DateTimeOffset? appealWindowClosesAt,
        Guid? reversedBy,
        DateTimeOffset? reversedAt,
        string? reversalReason,
        string? exportedPeriod,
        Guid? reviewBatchId,
        bool hasOpenAppeal,
        Guid? attendanceRecordId = null)
    {
        var fine = new Fine(
            id, tenantId, employeeId, storeId, source, amount, issuedAt,
            DefaultAppealWindowHours, fineTypeId, leaveRequestId, issuedBy,
            photoEvidenceUrl, idempotencyKey, attendanceRecordId)
        {
            Status = status,
            PublishedAt = publishedAt,
            ReviewedBy = reviewedBy,
            ReviewDecisionReason = reviewDecisionReason,
            AppealWindowClosesAt = appealWindowClosesAt,
            ReversedBy = reversedBy,
            ReversedAt = reversedAt,
            ReversalReason = reversalReason,
            ExportedPeriod = exportedPeriod,
            ReviewBatchId = reviewBatchId,
            HasOpenAppeal = hasOpenAppeal,
        };
        return fine;
    }

    /// <summary>İşçi/mağaza meneceri/HR görünüşlərində göstərilə bilərmi.
    /// Kamera operatorunun ÖZ fəaliyyət siyahısı bu qaydadan istisnadır.
    ///
    /// <para>
    /// <b>Niyə status DEYİL, <c>PublishedAt</c>:</b> əvvəl qayda
    /// «<c>Status is not PendingReview</c>» idi. <c>DiscardInReview</c> («İcmalda Sil»)
    /// isə məhz «heç vaxt görünməməli» halı yaradır — statusu <c>Reversed</c>-ə çevirir,
    /// <c>PublishedAt</c>-i NULL saxlayır. Nəticədə İCMALDAN SİLİNMİŞ cərimə işçinin
    /// kiosk kartında «(ləğv edilib)» kimi görünürdü: işçi heç vaxt mövcud olmamış
    /// cəriməni görür və ona etiraz göndərə bilirdi. Görünmə indi tək bir fakta
    /// bağlıdır — cərimə NƏŞR OLUNUBMU.
    /// </para>
    /// </summary>
    public bool IsVisibleToEmployee => PublishedAt is not null;

    /// <summary>«Bütün Filiallara Göndər» — cərimə işçiyə açılır. Etiraz
    /// pəncərəsi MƏHZ BURADA başlayır.</summary>
    /// <param name="appealWindowHours">Tenant-ın nəşr anındakı
    /// <c>FINE_APPEAL_WINDOW_HOURS</c> limiti. Verilmirsə obyektin yaradılışda
    /// dondurduğu dəyər saxlanılır.</param>
    public void Publish(Guid reviewedBy, DateTimeOffset publishedAt, int? appealWindowHours = null, Guid? reviewBatchId = null)
    {
        if (Status is not FineStatus.PendingReview)
            throw new DomainRuleException($"Yalnız icmal gözləyən cərimə nəşr edilə bilər, cari status: {Status}");
        if (appealWindowHours is int hours)
        {
            if (hours <= 0)
                throw new DomainRuleException("Etiraz pəncərəsi müsbət saat olmalıdır.");
            AppealWindowHours = hours;
        }
        Status = FineStatus.Published;
        PublishedAt = publishedAt;
        ReviewedBy = reviewedBy;
        AppealWindowClosesAt = publishedAt.AddHours(AppealWindowHours);
        if (reviewBatchId is Guid batch)
            ReviewBatchId = batch;

        // İşçi cəriməni MƏHZ bu anda görür və etiraz saatı bu andan işləyir — bildiriş
        // buradan getməlidir (FineIssuedEvent-dən YOX: o an cərimə hələ icmaldadır və
        // işçiyə demək «təsdiqlənməmiş cəriməni» göstərmək olardı).
        RecordEvent(new FinePublishedEvent(
            Id, EmployeeId, TenantId, Amount, AppealWindowHours, AppealWindowClosesAt.Value, publishedAt));
    }

    /// <summary>İcmalda «Sil» seçimi — qeyd FİZİKİ SİLİNMİR, <see cref="FineStatus.Reversed"/> olur.
    /// Bu, <see cref="Reverse"/>-dən fərqlidir: orada cərimə artıq işçiyə görünüb və
    /// etiraz nəticəsində ləğv olunur; burada isə heç vaxt görünməyib.</summary>
    public void DiscardInReview(Guid reviewedBy, DateTimeOffset reviewedAt, string reason, Guid? reviewBatchId = null)
    {
        if (Status is not FineStatus.PendingReview)
            throw new DomainRuleException($"Yalnız icmal gözləyən cərimə bu yolla ləğv edilə bilər, cari status: {Status}");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReversalReasonLength)
            throw new DomainRuleException($"Ləğv səbəbi minimum {MinReversalReasonLength} simvol olmalıdır.");

        Status = FineStatus.Reversed;
        Amount = Money.Zero;
        ReviewedBy = reviewedBy;
        ReviewDecisionReason = cleaned;
        ReversedBy = reviewedBy;
        ReversedAt = reviewedAt;
        ReversalReason = cleaned;
        if (reviewBatchId is Guid batch)
            ReviewBatchId = batch;
    }

    /// <summary>İşçi etiraz göndərdi — cərimə MÜBAHİSƏLİ olur (M-6). Qərar
    /// verilənə qədər export-a düşmür.</summary>
    public void MarkAppealOpened() => HasOpenAppeal = true;

    /// <summary>Etiraza QƏRAR verildi (qəbul və ya rədd) — mübahisə bağlandı.</summary>
    public void MarkAppealDecided() => HasOpenAppeal = false;

    /// <summary>Export-dan SONRA ləğv/azaldılıb — maaşda düzəliş lazımdır (M-6).
    /// <see cref="ExportedPeriod"/> QƏSDƏN sıfırlanmır: növbəti export sətri
    /// yenidən tutub ikiqat kəsinti yaratmasın.</summary>
    public bool RequiresPayrollCorrection =>
        ExportedPeriod is not null && (Status is FineStatus.Reversed or FineStatus.Reduced);

    /// <summary>Nəşr olunmamış cərimənin pəncərəsi hələ AÇILMAYIB — «bağlanıb»
    /// deyib export-a icazə vermək olardı, ona görə <c>true</c> qaytarılır.
    /// <para>
    /// <b>Diqqət:</b> bu, «etiraz göndərilə bilər» demək DEYİL. Etiraz qapısı
    /// <see cref="IsVisibleToEmployee"/> ilə birlikdə işləyir: nəşr olunmamış sətir işçiyə
    /// onsuz da görünmür. İkisini bir metoda yığmaq export məntiqini pozardı — orada
    /// «pəncərə hələ açılmayıb» məhz <c>true</c> olmalıdır.
    /// </para></summary>
    public bool IsAppealWindowOpen(DateTimeOffset now)
    {
        if (AppealWindowClosesAt is null) return true;
        return now < AppealWindowClosesAt.Value;
    }

    /// <summary>Etirazın nəticəsi: cərimə ləğv və ya azaldılır. Orijinal qeyd
    /// SİLİNMİR — <see cref="OriginalAmount"/> saxlanılır, yalnız statusu dəyişir.</summary>
    /// <param name="newAmount"><c>null</c> və ya sıfır olarsa tam ləğv; müsbətdirsə
    /// azaldılır. Mənfi dəyər QƏBUL EDİLMİR (D-R2-01 audit tapıntısı: sükutla
    /// «tam ləğv»ə çevrilmə hüquqi risk olardı).</param>
    public void Reverse(Guid decidedBy, DateTimeOffset decidedAt, string reason, Guid? appealId = null, Money? newAmount = null)
    {
        if (Status is not FineStatus.Published)
            throw new DomainRuleException($"Yalnız nəşr olunmuş cərimə ləğv edilə bilər, cari status: {Status}");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReversalReasonLength)
            throw new DomainRuleException($"Ləğv səbəbi minimum {MinReversalReasonLength} simvol olmalıdır.");
        if (newAmount is Money value && value.IsNegative)
            throw new DomainRuleException("Yeni məbləğ mənfi ola bilməz.");

        if (newAmount is Money positive && positive.IsPositive)
        {
            if (positive >= OriginalAmount)
                throw new DomainRuleException("Azaldılmış məbləğ orijinaldan kiçik olmalıdır.");
            Amount = positive;
            Status = FineStatus.Reduced;
        }
        else
        {
            Amount = Money.Zero;
            Status = FineStatus.Reversed;
        }

        ReversedBy = decidedBy;
        ReversedAt = decidedAt;
        ReversalReason = cleaned;

        RecordEvent(new FineReversedEvent(Id, appealId, decidedBy, Amount, TenantId, decidedAt));
    }

    /// <summary>Premiya&amp;Cərimə hesabatına düşə bilərmi (bölmə 6, LOCK MEXANİZMİ).
    /// Dörd şərt: nəşr olunub + pəncərə bağlıdır + əvvəllər export olunmayıb +
    /// qərarsız etirazı yoxdur.</summary>
    public bool IsExportable(DateTimeOffset now)
    {
        if (!FineStatusExtensions.Exportable.Contains(Status)) return false;
        if (ExportedPeriod is not null) return false;
        if (HasOpenAppeal) return false;                // M-6: MÜBAHİSƏLİ — pul kəsintisi mübahisənin nəticəsindən əvvəl edilə bilməz.
        return !IsAppealWindowOpen(now);
    }

    /// <summary>Export edilmiş kimi işarələyir (<c>YYYY-MM</c>) — təkrar tutulmanın qarşısını alır.</summary>
    public void MarkExported(string period, DateTimeOffset now)
    {
        if (!IsExportable(now))
            throw new DomainRuleException(
                "Bu cərimə hələ export edilə bilməz — etiraz pəncərəsi açıqdır, qərarsız etiraz var, cərimə ləğv edilib və ya artıq export olunub.");
        ExportedPeriod = period;
    }
}

/// <summary>Domendəki biznes qaydası pozulanda atılır — infrastruktur istisnaları ilə qarışmasın.</summary>
public sealed class DomainRuleException : Exception
{
    public DomainRuleException(string message) : base(message) { }
    public DomainRuleException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Cərimə yaradıldı — audit və bildiriş üçün.</summary>
public sealed record FineIssuedEvent(
    Guid FineId,
    Guid EmployeeId,
    Guid StoreId,
    FineSource Source,
    Money Amount,
    Guid TenantId,
    Guid? IssuedBy,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Cərimə nəşr olundu — işçi onu indi görür, etiraz pəncərəsi açıldı.</summary>
public sealed record FinePublishedEvent(
    Guid FineId,
    Guid EmployeeId,
    Guid TenantId,
    Money Amount,
    int AppealWindowHours,
    DateTimeOffset AppealWindowClosesAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Cərimə ləğv/azaldıldı — audit və bildiriş üçün.</summary>
public sealed record FineReversedEvent(
    Guid FineId,
    Guid? AppealId,
    Guid DecidedBy,
    Money NewAmount,
    Guid TenantId,
    DateTimeOffset OccurredAt) : IDomainEvent;
