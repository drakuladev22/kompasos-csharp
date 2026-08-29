using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 7 — Python <c>document_compliance.py</c> köçürməsi.
/// <para>
/// Bir işçinin AKTİV bloklayıcı sənədlərinin <b>hazırkı</b> vəziyyətini qiymətləndirir.
/// <b>YAZMIR</b> — məsləhət, planlamanın nəticəsi deyil (fail-open).
/// </para>
/// <para>
/// <b>Niyə <see cref="IServerClock"/>, <c>shiftDate</c> deyil:</b> «bu işçinin
/// bloklayıcı sənədi HAZIRDA bitibmi?» — HR-in narahatlığı gələcək tarixdə deyil,
/// işçinin BU AN mağazada olub-olmaması ilə bağlıdır (sanitar kitabçası, iş
/// icazəsi HAZIRDA qüvvədə olmalıdır). Determinizm üçün <c>DateTime.Now</c> YOX.
/// </para>
/// </summary>
public sealed class DocumentComplianceUseCase
{
    private readonly IEmployeeDocumentRepository _documents;
    private readonly IServerClock _clock;

    public DocumentComplianceUseCase(IEmployeeDocumentRepository documents, IServerClock clock)
    {
        _documents = documents;
        _clock = clock;
    }

    /// <summary>
    /// İşçinin aktiv, bloklayıcı, bitmə-tarixli sənədlərini yoxlayır.
    /// Untrusted clock halında BOŞ nəticə qaytarır — məsləhət hesabatı planı bloklamamalıdır.
    /// </summary>
    public async Task<IReadOnlyList<DocumentRuleFinding>> ReviewAsync(
        Guid tenantId, Guid employeeId,
        int expiryWarningDays = DocumentRuleEvaluator.DefaultExpiryWarningDays,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return System.Array.Empty<DocumentRuleFinding>();

        var records = await _documents.ListBlockingForEmployeeAsync(TenantScope.Create(tenantId), employeeId, ct).ConfigureAwait(false);
        var referenceDate = DateOnly.FromDateTime(now.UtcDateTime);
        var snapshots = new List<BlockingDocumentSnapshot>(records.Count);
        foreach (var r in records)
        {
            // ExpiryDate=null (müddətsiz) sətirlər əlavə süzgəclə kənarda qalır — heç vaxt «bitmiş» ola bilməz.
            if (r.ExpiryDate is not null)
                snapshots.Add(new BlockingDocumentSnapshot(r.DocType, r.DocNumber, r.ExpiryDate));
        }
        return DocumentRuleEvaluator.Evaluate(referenceDate, snapshots, expiryWarningDays);
    }
}
