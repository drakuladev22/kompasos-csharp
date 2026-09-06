using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Onboarding;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Onboarding;

/// <summary>
/// SPEC bölmə 7 (Python `first_run_setup.py` köçürməsi) — İlk quraşdırma sihirbazı.
/// <para>
/// <b>Niyə `UserManagementUseCase`-dən ayrıdır:</b> həmin use case hər əməliyyatda `actor: Employee`
/// tələb edir və `can_manage_employees` yoxlayır. İlk quraşdırmada isə HEÇ BİR istifadəçi yoxdur;
/// «sistem aktoru» uydursaydıq, o daimi qalar və səlahiyyət yoxlamasını yan keçən yol olardı.
/// </para>
/// <para>
/// <b>Bir dəfəlik zəmanət:</b> həm <see cref="IsRequiredAsync"/>, həm də <see cref="CompleteAsync"/>-in
/// başında admin sayğacı yoxlanır — sihirbaz eyni anda iki cihazda açıq qala bilər.
/// </para>
/// <para>
/// <b>SETUP-3:</b> «tenant sahibsizdirmi?» sualı flag sayğacı ilə DEYİL, EXECUTIVE (Root+CEO)
/// pilləsi ilə cavablanır — sihirbaz `CEO` yaradır, `can_manage_license` isə ROOT-only flag-dir.
/// </para>
/// </summary>
public sealed class FirstRunSetupUseCase
{
    /// <summary>Bölmə 2 tövsiyəsi — bundan az admin qalarsa xəbərdarlıq.
    /// FALLBACK-dır; həqiqi mənbə <c>system_limits.SETUP_RECOMMENDED_ADMIN_COUNT</c>.</summary>
    public const int DefaultRecommendedAdminCount = 2;

    private readonly IFirstRunEmployeeWriter _employees;
    private readonly IFirstRunStoreWriter _stores;
    private readonly IFirstRunPositionLookup _positions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly ITenantProvisioning? _provisioning;

    public FirstRunSetupUseCase(
        IFirstRunEmployeeWriter employees, IFirstRunStoreWriter stores,
        IFirstRunPositionLookup positions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        ITenantProvisioning? provisioning = null)
    {
        _employees = employees;
        _stores = stores;
        _positions = positions;
        _clock = clock;
        _events = events;
        _audit = audit;
        _provisioning = provisioning;
    }

    /// <summary>Sihirbaz göstərilməlidirmi — tenant boşdur (admin sayı = 0).</summary>
    public async Task<bool> IsRequiredAsync(Guid tenantId, CancellationToken ct = default)
        => await _employees.CountActiveExecutivesAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false) == 0;

    public async Task<SetupResult> CompleteAsync(
        Guid tenantId, ExecutiveAccountDraft executive, IReadOnlyList<StoreDraft> stores,
        IReadOnlyList<InviteDraft>? invites = null,
        bool provisionTenant = false,
        int recommendedAdminCount = DefaultRecommendedAdminCount,
        CancellationToken ct = default)
    {
        if (stores is null || stores.Count == 0)
            return new SetupResult(SetupOutcome.NoStores, null);

        // İkinci nüsxə — sihirbaz digər cihazda tamamlanmış ola bilər.
        var scope = TenantScope.Create(tenantId);
        var existingAdmins = await _employees.CountActiveExecutivesAsync(scope, tenantId, ct).ConfigureAwait(false);
        if (existingAdmins > 0)
        {
            await _audit.WriteAsync("setup.repeat_blocked", null, scope, ct).ConfigureAwait(false);
            return new SetupResult(SetupOutcome.AlreadyCompleted, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new SetupResult(SetupOutcome.UntrustedClock, null);

        // TENANT SƏTRİ ROLLARDAN ƏVVƏL (Python izahı): `positions` seed-i FK ilə `license_tenants`-a
        // bağlıdır; sıranı dəyişsək «rol tapılmadı» əvəzinə səbəb tenant olardı.
        if (provisionTenant)
        {
            if (_provisioning is null)
                return new SetupResult(SetupOutcome.ProvisioningPortMissing, null);
            if (string.IsNullOrWhiteSpace(executive.RecoveryEmail))
                return new SetupResult(SetupOutcome.RecoveryEmailRequired, null);
            var name = ResolveTenantName(stores);

            // LÖVBƏR SƏTRİ ROOT SCOPE TƏLƏB EDİR. `license_tenants` cross-tenant
            // metadata-dır: orada tenant-in İLK dəfə mövcudluğu elan olunur, yəni adi
            // tenant scope-u ilə yazmaq «öz kimliyini özü yaratmaq» olardı. İmplementasiya
            // bunu açıq bloklayır (`SupabaseFirstRunSetupStores`: `if (!tenantScope.IsRoot)
            // throw new UnauthorizedAccessException(...)`).
            //
            // BUG: burada `scope` (IsRoot=false) ötürülürdü, halbuki sihirbazda
            // `_provisionTenant = true` DEFOLTDUR — yəni standart yol 100% hallarda
            // `UnauthorizedAccessException` ilə dayanırdı və müştəri ilk hesabını
            // yarada bilmirdi. Qalan bütün yazılar (mağaza, CEO, dəvətlər) `scope`
            // altında qalır — cross-tenant genişlənmə YOXDUR, yalnız lövbər sətri.
            await _provisioning.EnsureSelfHostedTenantAsync(
                TenantScope.Root, tenantId, name, executive.RecoveryEmail!, ct).ConfigureAwait(false);
        }

        // SİHİRBAZ `CEO` YARADIR (SEC-024): Root təchizatçının pilləsidir. Sənədin başlığına bax.
        var ceoPositionId = await _positions.GetPositionIdByRoleCodeAsync(scope, tenantId, "CEO", ct).ConfigureAwait(false);
        if (ceoPositionId is null)
            return new SetupResult(SetupOutcome.PositionSeedMissing, null);

        // 1. Mağazalar — işçi onlara bağlanacağı üçün əvvəlcə.
        var storeIds = new List<Guid>(stores.Count);
        foreach (var draft in stores)
        {
            var storeId = Guid.NewGuid();
            await _stores.CreateAsync(
                scope,
                storeId, tenantId,
                RequireText(draft.Code, "Mağaza kodu"),
                RequireText(draft.Name, "Mağaza adı"),
                RequireText(draft.Brand, "Brend"),
                (draft.Address ?? string.Empty).Trim(), ct).ConfigureAwait(false);
            storeIds.Add(storeId);
        }

        // 2. Müştərinin ən yüksək hesabı — `CEO`.
        var executiveId = Guid.NewGuid();
        await _employees.CreateAsync(
            scope,
            executiveId, tenantId, ceoPositionId.Value,
            RequireText(executive.FirstName, "Ad"),
            RequireText(executive.LastName, "Soyad"),
            storeId: null,  // CEO bütün şəbəkəyə baxır — bir mağazaya bağlansa hesabatlar sükutla məhdudlaşardı.
            RequireText(executive.Username, "İstifadəçi adı"),
            executive.RecoveryEmail,
            executive.Password,
            mustChangePassword: false,   // İLK hesab özü şifrəni təyin edir.
            ct).ConfigureAwait(false);

        // 3. Dəvətlər.
        var invitedIds = new List<Guid>();
        foreach (var invite in invites ?? Array.Empty<InviteDraft>())
        {
            var positionId = await _positions.GetPositionIdByRoleCodeAsync(scope, tenantId, invite.RoleCode, ct).ConfigureAwait(false);
            if (positionId is null)
                return new SetupResult(SetupOutcome.PositionSeedMissing, null);
            var invitedId = Guid.NewGuid();
            await _employees.CreateAsync(
                scope,
                invitedId, tenantId, positionId.Value,
                RequireText(invite.FirstName, "Ad"),
                RequireText(invite.LastName, "Soyad"),
                invite.StoreId,
                RequireText(invite.Username, "İstifadəçi adı"),
                invite.NotificationEmail,
                invite.TemporaryPassword,
                mustChangePassword: true,   // Bölmə 2: dəvət olunan MƏCBURİ dəyişdirir.
                ct).ConfigureAwait(false);
            invitedIds.Add(invitedId);
        }

        SetupChecklist checklist;
        try
        {
            checklist = SetupChecklist.Complete(
                tenantId, executiveId, storeIds, invitedIds,
                existingAdminCount: 0, recommendedAdminCount, now);
        }
        catch (InvalidOperationException)
        {
            return new SetupResult(SetupOutcome.NoStores, null);
        }

        await _events.DispatchAllAsync(checklist.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("setup.completed", executiveId, scope, ct).ConfigureAwait(false);
        return new SetupResult(SetupOutcome.Ok, checklist);
    }

    private static string RequireText(string raw, string label)
    {
        var cleaned = string.Join(" ", (raw ?? string.Empty).Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length == 0)
            throw new InvalidOperationException($"{label} boş ola bilməz.");
        return cleaned;
    }

    private static string ResolveTenantName(IReadOnlyList<StoreDraft> stores)
    {
        // İlk mağazanın brendi/adı — ayrıca «şirkət adı» sahəsi əlavə ETMİRİK (Python izahı):
        // iki ad sahəsi istifadəçini «hansı fərqlidir?» sualına gətirər.
        foreach (var draft in stores)
        {
            foreach (var candidate in new[] { draft.Brand, draft.Name })
            {
                var cleaned = string.Join(" ", (candidate ?? string.Empty)
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (cleaned.Length > 0) return cleaned;
            }
        }
        return "KompasOS quraşdırması";
    }
}

public enum SetupOutcome
{
    Ok = 0,
    AlreadyCompleted = 1,
    UntrustedClock = 2,
    NoStores = 3,
    PositionSeedMissing = 4,
    ProvisioningPortMissing = 5,
    RecoveryEmailRequired = 6,
}

public sealed record SetupResult(SetupOutcome Outcome, SetupChecklist? Checklist);
