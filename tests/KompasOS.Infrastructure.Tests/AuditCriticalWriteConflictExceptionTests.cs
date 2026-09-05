using System;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-04 — <b>rədd edilmiş yazı SÜKUTLA UĞUR SAYILMIR.</b>
///
/// <para>
/// <c>ON CONFLICT … DO UPDATE … WHERE</c> qapısı işə düşəndə Postgres istisna ATMIR —
/// <c>ExecuteNonQuery</c> sadəcə <c>0</c> qaytarır. Yəni qapını əlavə etmək TƏK BAŞINA
/// bəs etmir: nəticə yoxlanılmasaydı, «ikinci operator birincinin qərarını əzdi» qüsuru
/// «ikinci operator heç nə yazmadı, amma yazdığını sandı» qüsuruna çevrilərdi — hər ikisi
/// eyni dərəcədə sükutludur.
/// </para>
/// </summary>
public class AuditCriticalWriteConflictExceptionTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // ─────────────────── leave_requests ─────────────────── //

    [Fact]
    public void Leave_Yazi_Tetbiq_Olunanda_Istisna_YOXDUR()
    {
        SupabaseLeaveRequestRepository.AssertWriteApplied(1, VerifiedLeave());
    }

    [Fact]
    public void Leave_Yazi_Tetbiq_Olunmayanda_Konflikt_UZE_CIXIR()
    {
        var request = VerifiedLeave();

        var ex = Assert.Throws<AuditCriticalWriteConflictException>(
            () => SupabaseLeaveRequestRepository.AssertWriteApplied(0, request));

        Assert.Equal("kompasos.leave_requests", ex.Table);
        Assert.Equal(request.Id, ex.RowId);
    }

    [Fact]
    public void Leave_Konflikti_Adi_Domen_Xetasi_Kimi_Tutula_BILMIR()
    {
        // Use case-lərdəki mövcud `catch (InvalidOperationException)` blokları konflikti
        // «bu əməliyyat mümkün deyil» mesajına çevirməməlidir — konflikt AYRICA hadisədir
        // və cavabı «sətri yenidən oxu»dur. Tip iyerarxiyası bunu struktur olaraq təmin edir.
        var ex = Assert.Throws<AuditCriticalWriteConflictException>(
            () => SupabaseLeaveRequestRepository.AssertWriteApplied(0, VerifiedLeave()));

        Assert.IsNotType<InvalidOperationException>(ex);

        // `ex is InvalidOperationException` kompilyator tərəfindən HƏMİŞƏ false sübut olunur
        // (CS0184) — yəni sətir icra zamanı heç nəyi qorumurdu, üstəlik CI-nin `/warnaserror`
        // qapısını sındırırdı. Eyni invariantı tip iyerarxiyası üzərindən yoxlamaq həm
        // xəbərdarlıqsızdır, həm də GÜCLÜDÜR: sinif sonradan `InvalidOperationException`-dan
        // törəsə, bu assert dərhal qırmızı olur.
        Assert.False(
            typeof(InvalidOperationException).IsAssignableFrom(typeof(AuditCriticalWriteConflictException)),
            "AuditCriticalWriteConflictException `InvalidOperationException`-dan törəməməlidir — "
            + "əks halda use case-lərdəki mövcud catch blokları audit konfliktini udardı.");
    }

    // ─────────────────── fines ─────────────────── //

    [Fact]
    public void Fine_Yazi_Tetbiq_Olunanda_Istisna_YOXDUR()
    {
        SupabaseFineRepository.AssertWriteApplied(1, PublishedFine());
    }

    [Fact]
    public void Fine_Yazi_Tetbiq_Olunmayanda_Konflikt_UZE_CIXIR()
    {
        var fine = PublishedFine();

        var ex = Assert.Throws<AuditCriticalWriteConflictException>(
            () => SupabaseFineRepository.AssertWriteApplied(0, fine));

        Assert.Equal("kompasos.fines", ex.Table);
        Assert.Equal(fine.Id, ex.RowId);
        // Mesaj operatora NƏ EDƏCƏYİNİ deyir — «naməlum xəta» deyil.
        Assert.Contains("təkrar", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ─────────────────── köməkçilər ─────────────────── //

    private static LeaveRequest VerifiedLeave() => LeaveRequest.Reconstitute(
        id: Guid.NewGuid(),
        tenantId: TenantId,
        employeeId: Guid.NewGuid(),
        storeId: Guid.NewGuid(),
        requestedTime: DateTimeOffset.UtcNow.AddMinutes(-90),
        leaveTypeId: null,
        allowanceMinutes: 60,
        ntpVerified: true,
        status: LeaveStatus.Verified,
        returnClaimedTime: DateTimeOffset.UtcNow.AddMinutes(-5),
        actualReturnTime: DateTimeOffset.UtcNow.AddMinutes(-5),
        verifiedAt: DateTimeOffset.UtcNow,
        verifiedBy: Guid.NewGuid(),
        escalatedAt: null,
        penalty: new LeavePenalty(85, 60, 25, 75));

    private static Fine PublishedFine() => Fine.Reconstitute(
        id: Guid.NewGuid(),
        tenantId: TenantId,
        employeeId: Guid.NewGuid(),
        storeId: Guid.NewGuid(),
        source: FineSource.AutoDelay,
        amount: new Money(50m),
        issuedAt: DateTimeOffset.UtcNow.AddHours(-1),
        fineTypeId: null,
        leaveRequestId: Guid.NewGuid(),
        issuedBy: Guid.NewGuid(),
        photoEvidenceUrl: null,
        idempotencyKey: null,
        status: FineStatus.Published,
        publishedAt: DateTimeOffset.UtcNow,
        reviewedBy: Guid.NewGuid(),
        reviewDecisionReason: null,
        appealWindowClosesAt: DateTimeOffset.UtcNow.AddHours(72),
        reversedBy: null,
        reversedAt: null,
        reversalReason: null,
        exportedPeriod: null,
        reviewBatchId: null,
        hasOpenAppeal: false);
}
