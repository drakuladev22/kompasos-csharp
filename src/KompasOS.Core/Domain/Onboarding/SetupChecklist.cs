using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Onboarding;

/// <summary>SPEC bölmə 7 — İlk Quraşdırma sihirbazının 4 addımı.</summary>
public enum SetupStep
{
    ExecutiveAccount = 0,   // CEO hesabı (SEC-024: Root DEYİL — bax use case başlığı)
    FirstStore = 1,
    ErpConnection = 2,       // İSTƏYƏ BAĞLI — keçilə bilər
    InviteStaff = 3,
}

/// <summary>Sihirbaza verilən ilk mağaza qeydiyyatı.</summary>
public sealed record StoreDraft(string Code, string Name, string Brand, string Address = "");

/// <summary>
/// Sihirbazın 1-ci addımı — müştərinin ən yüksək hesabı (`CEO`, SEC-024).
/// <para>
/// Sinif adı «executive» seçildi çünki SEC-024 sihirbazın yaratdığı hesabı Root-dan CEO-ya
/// dəyişdi. `Root` təchizatçının pilləsidir; sihirbaz onu YARATMIR.
/// </para>
/// </summary>
public sealed record ExecutiveAccountDraft(
    string FirstName, string LastName, string Username, string Password,
    string? RecoveryEmail = null);

/// <summary>Dəvət — HR_Admin / Store Manager. `MustChangePassword=true` doğulur.</summary>
public sealed record InviteDraft(
    string FirstName, string LastName, string Username, string RoleCode,
    string TemporaryPassword, Guid? StoreId = null, string? NotificationEmail = null);

/// <summary>
/// SPEC bölmə 7 (Python `first_run_setup.py` köçürməsi) — Tamamlanmış quraşdırma checklist-i.
/// <para>
/// <b>Bir dəfəlik zəmanət:</b> checklist YALNIZ tenant boşdursa yazılır (admin sayı = 0).
/// Domendə «MarkComplete» sadəcə audit-oxunan yazıdır; use case təkrar-cəhdləri hər dəfə
/// yeni sayğaca görə yoxlayır.
/// </para>
/// </summary>
public sealed class SetupChecklist : AggregateRoot
{
    public const int MinReasonLength = 2;

    private SetupChecklist(
        Guid tenantId, Guid rootEmployeeId, IReadOnlyList<Guid> storeIds,
        IReadOnlyList<Guid> invitedEmployeeIds, string? singleAdminWarning,
        DateTimeOffset completedAtUtc)
    {
        TenantId = tenantId;
        RootEmployeeId = rootEmployeeId;
        StoreIds = storeIds;
        InvitedEmployeeIds = invitedEmployeeIds;
        SingleAdminWarning = singleAdminWarning;
        CompletedAtUtc = completedAtUtc;
    }

    public Guid TenantId { get; }
    public Guid RootEmployeeId { get; }
    public IReadOnlyList<Guid> StoreIds { get; }
    public IReadOnlyList<Guid> InvitedEmployeeIds { get; }
    /// <summary>Bölmə 2 tövsiyəsi (bloklamayan): tək admin qalıbsa xəbərdarlıq.</summary>
    public string? SingleAdminWarning { get; }
    public DateTimeOffset CompletedAtUtc { get; }

    public bool HasWarning => SingleAdminWarning is not null;

    public static SetupChecklist Complete(
        Guid tenantId, Guid rootEmployeeId, IReadOnlyList<Guid> storeIds,
        IReadOnlyList<Guid> invitedEmployeeIds, int existingAdminCount,
        int recommendedAdminCount, DateTimeOffset atUtc)
    {
        if (atUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("UTC olmalıdır.", nameof(atUtc));
        if (storeIds is null || storeIds.Count == 0)
            throw new InvalidOperationException("Ən azı bir mağaza olmalıdır.");

        // TÖVSİYƏ, MƏCBURİYYƏT DEYİL (Python izahı): tək nəfərlik biznes quraşdırmanı tamamlaya
        // bilməlidir. Xəbərdarlıq göstərilir, amma heç nə bloklanmır.
        var totalAdmins = existingAdminCount + 1; // +1 = yeni yaradılan CEO
        var warning = totalAdmins < recommendedAdminCount
            ? "Hazırda tək Root/CEO hesabı var. Bloklanma halında sistemə heç kim daxil ola bilməyəcək — ikinci müstəqil hesab tövsiyə olunur."
            : null;

        var checklist = new SetupChecklist(tenantId, rootEmployeeId, storeIds, invitedEmployeeIds,
            warning, atUtc);
        checklist.RecordEvent(new SetupCompletedEvent(tenantId, rootEmployeeId, storeIds.Count, invitedEmployeeIds.Count, atUtc));
        return checklist;
    }
}

public sealed record SetupCompletedEvent(
    Guid TenantId, Guid RootEmployeeId, int StoreCount, int InvitedCount, DateTimeOffset OccurredAt) : IDomainEvent;
