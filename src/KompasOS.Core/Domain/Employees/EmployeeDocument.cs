using System;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// SPEC Faza 7 — İşçi sənədi/müqaviləsi aqreqatı (Python <c>employee_document.py</c> köçürməsi).
/// <para>
/// <b>Fiziki DELETE YOXDUR:</b> müddəti bitmiş sənəd keçmiş növbə təyinatının niyə icazəli
/// olduğunu SÜBUT edir — soft delete (<see cref="Deactivate"/>) yeganə yol.
/// </para>
/// <para>
/// <b><see cref="DocType"/> yaradılışdan sonra DƏYİŞMİR:</b> növ sətrin identitidir. Növ dəyişsəydi,
/// keçmiş audit «MUQAVILE bitib» xəbərdarlığının həqiqətən müqaviləyə aid olduğuna zəmanət qalmazdı.
/// Yeni növ lazımdırsa, YENİ sətir yaradılır.
/// </para>
/// </summary>
public sealed class EmployeeDocument : AggregateRoot
{
    /// <summary>DB CHECK güzgüsü — sxem sərhədi.</summary>
    public const int MinDocTypeLength = 2;
    /// <summary>Domen qaydası — «niyə söndürülüb?» sualı «ok» kimi bir sözlə cavablanmasın.</summary>
    public const int MinDeactivationReasonLength = 5;

    public EmployeeDocument(
        Guid documentId, Guid tenantId, Guid employeeId,
        string docType, string? docNumber, string? fileRef,
        DateOnly? expiryDate, bool isBlocking,
        Guid? uploadedBy,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool isActive = true,
        DateTimeOffset? deactivatedAt = null, Guid? deactivatedBy = null,
        string? deactivationReason = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        var cleanedType = (docType ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanedType.Length < MinDocTypeLength)
            throw new InvalidOperationException(
                $"Sənəd növü minimum {MinDocTypeLength} simvol olmalıdır.");
        // chk_employee_document_deactivation güzgüsü.
        if (!isActive && (deactivatedAt is null || deactivatedBy is null || string.IsNullOrWhiteSpace(deactivationReason)))
            throw new InvalidOperationException(
                "Deaktiv sənəd söndürülmə anını, şəxsini və səbəbini tələb edir.");
        if (deactivatedAt is DateTimeOffset dat) RequireUtc(dat, nameof(deactivatedAt));

        Id = documentId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        DocType = cleanedType;
        DocNumber = Normalize(docNumber);
        FileRef = Normalize(fileRef);
        ExpiryDate = expiryDate;
        IsBlocking = isBlocking;
        UploadedBy = uploadedBy;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        IsActive = isActive;
        DeactivatedAt = deactivatedAt;
        DeactivatedBy = deactivatedBy;
        DeactivationReason = deactivationReason;

        RecordEvent(new EmployeeDocumentRecordedEvent(
            documentId, tenantId, employeeId, cleanedType, isBlocking, uploadedBy, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    /// <summary>YARADILIŞDAN SONRA DƏYİŞMİR — sətrin identiti hissəsidir.</summary>
    public string DocType { get; }
    public string? DocNumber { get; private set; }
    public string? FileRef { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public bool IsBlocking { get; private set; }
    public Guid? UploadedBy { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public Guid? DeactivatedBy { get; private set; }
    public string? DeactivationReason { get; private set; }

    /// <summary>Redaktə edilə bilən sahələri yeniləyir (<see cref="DocType"/> DƏYİŞMİR).</summary>
    public void Update(string? docNumber, DateOnly? expiryDate, bool isBlocking, DateTimeOffset now)
    {
        RequireActive("Deaktiv sənəd redaktə edilə bilməz.");
        RequireUtc(now, nameof(now));
        DocNumber = Normalize(docNumber);
        ExpiryDate = expiryDate;
        IsBlocking = isBlocking;
        UpdatedAt = now;
    }

    public void AttachFile(string fileRef, DateTimeOffset now)
    {
        RequireActive("Deaktiv sənədə fayl bağlana bilməz.");
        RequireUtc(now, nameof(now));
        var cleaned = (fileRef ?? string.Empty).Trim();
        if (cleaned.Length == 0)
            throw new InvalidOperationException("Fayl istinadı boş ola bilməz.");
        FileRef = cleaned;
        UpdatedAt = now;
    }

    /// <summary>Soft delete — sətir SİLİNMİR. Səbəb MƏCBURİDİR.</summary>
    public void Deactivate(string reason, Guid deactivatedBy, DateTimeOffset now,
        int minReasonLength = MinDeactivationReasonLength)
    {
        if (!IsActive)
            throw new InvalidOperationException("Bu sənəd artıq deaktivdir.");
        RequireUtc(now, nameof(now));
        var cleaned = (reason ?? string.Empty).Trim();
        var threshold = Math.Max(0, minReasonLength);
        if (cleaned.Length < threshold)
            throw new InvalidOperationException(
                $"Deaktivasiya səbəbi minimum {threshold} simvol olmalıdır.");
        IsActive = false;
        DeactivatedAt = now;
        DeactivatedBy = deactivatedBy;
        DeactivationReason = cleaned;
        UpdatedAt = now;
    }

    /// <summary><paramref name="referenceDate"/>-də sənəd artıq bitibmi.
    /// SƏRHƏD: bitmə tarixinin ÖZÜ hələ bitmiş sayılmır (standart müqavilə konvensiyası).</summary>
    public bool IsExpiredOn(DateOnly referenceDate)
    {
        if (ExpiryDate is null) return false;   // müddətsiz
        return ExpiryDate.Value < referenceDate;
    }

    private void RequireActive(string message)
    {
        if (!IsActive) throw new InvalidOperationException(message);
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record EmployeeDocumentRecordedEvent(
    Guid DocumentId, Guid TenantId, Guid EmployeeId,
    string DocType, bool IsBlocking, Guid? UploadedBy,
    DateTimeOffset OccurredAt) : IDomainEvent;
