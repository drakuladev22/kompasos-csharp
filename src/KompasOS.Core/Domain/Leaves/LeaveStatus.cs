namespace KompasOS.Core.Domain.Leaves;

/// <summary>İcazə sorğusunun vəziyyəti — DB-dəki <c>leave_requests.status</c> ilə eynidir (SPEC bölmə 4).</summary>
public enum LeaveStatus
{
    /// <summary>🔵 Xaricdə — STEP 1 tamamlandı, işçi mağazadan çıxdı.</summary>
    Outside = 0,

    /// <summary>🟡 Gözləyir — STEP 2 tamamlandı, kamera operatorunun təsdiqi gözlənilir.</summary>
    PendingReturnVerification = 1,

    /// <summary>✅ Təsdiq olundu — STEP 3A.</summary>
    Verified = 2,

    /// <summary>⚠️ Timeout eskalasiyası (45+ dəq. cavabsız) — HR_Admin/CEO manual həll etməlidir.
    /// Store Manager QƏSDƏN istisna edilib (dual-control tiering, bölmə 4).</summary>
    TimeoutEscalated = 3,

    /// <summary>Ləğv edildi (məs. işçi səhvən açıb).</summary>
    Cancelled = 4,
}

/// <summary>Manual override statusu — SPEC dual-control gecikməsi üçün.</summary>
public enum OverrideStatus
{
    None = 0,
    PendingDualControl = 1,
    Approved = 2,
    /// <summary>Təsdiqçi «yox» dedi VƏ YA təsdiq müddəti bitdi. İki halı ayırd
    /// etmək üçün DB enum-unu genişləndirmək YERİNƏ <c>rejected_by</c> sahəsinin
    /// dolu/boş olmasına baxılır (dolu = insan, boş = timeout).</summary>
    Rejected = 3,
}

public static class LeaveStatusExtensions
{
    /// <summary>İşçinin «açıq» icazəsi varmı — STEP 1-in təkrarlanmasını bloklayır.</summary>
    public static bool IsOpen(this LeaveStatus status) => status is
        LeaveStatus.Outside or
        LeaveStatus.PendingReturnVerification or
        LeaveStatus.TimeoutEscalated;
}
