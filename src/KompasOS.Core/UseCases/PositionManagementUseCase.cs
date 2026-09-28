using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 3 / Faza 5 — Custom rol/vəzifə idarəetməsi (Python <c>position_management.py</c> köçürməsi).
/// <para>
/// <b>İki flag, iki fərqli iş:</b>
/// <list type="bullet">
/// <item><c>can_manage_permissions</c> → YENİ FLAG yaratmaq (yalnız Root, Permission Registry).</item>
/// <item><c>can_manage_positions</c> → MÖVCUD flag-lərdən YENİ ROL tərtib etmək (Root VƏ CEO).</item>
/// </list>
/// Bu use case İKİNCİSİDİR.
/// </para>
/// <para>
/// <b>Custom rol qadağanı yan keçə bilmir</b> — dörd qatda:
/// <list type="number">
/// <item><see cref="Position.EffectiveSystemRole"/> — custom rol prioritetinə görə ən yaxın sistem rolu kimi qiymətləndirilir;</item>
/// <item><see cref="PermissionGuard.CanGrant"/> — hardlock + anti-fraud;</item>
/// <item><see cref="Position.IsCameraType"/> — kamera flag-ləri yalnız açıq «kamera-tipli» rollarda;</item>
/// <item><see cref="Position.IsStoreTier"/> — anti-fraud flag-lər «mağaza-pilləli» custom rolda ola bilməz.</item>
/// </list>
/// Bu modul həmin qatları ÇAĞIRIR, təkrar yazmır.
/// </para>
/// </summary>
public sealed class PositionManagementUseCase
{
    public const int MinRoleNameLength = 2;
    public const int MaxRoleNameLength = 80;

    private readonly IPositionRepository _positions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public PositionManagementUseCase(IPositionRepository positions, IServerClock clock, IAuditLog audit)
    {
        _positions = positions;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>
    /// Aktorun TOXUNA BİLDİYİ rollar — sistem rolları ayrıca <see cref="RoleSummary.IsEditable"/>=<c>false</c> ilə işarələnir.
    /// <para>
    /// Süzgəc TƏHLÜKƏSİZLİK QAPISI DEYİL, onun GÖRÜNTÜSÜDÜR. Əsl qapı
    /// <see cref="Position.AssertMayBeEditedBy"/>-dədir və ekranı yan keçən kod da ona tabedir
    /// (bölmə 3 «GÖRMƏK = SƏLAHİYYƏTİN OLMASI» prinsipi).
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<RoleSummary>> ListRolesAsync(
        Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, now);

        var all = await _positions.ListForTenantAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
        var visible = new List<RoleSummary>();
        foreach (var p in all)
        {
            // Aktor kifayət qədər yüksək pillədə deyilsə görməsin — istisna əvəzinə süzgəc.
            if (actor.Position.EffectiveSystemRole != SystemRole.Root && !actor.Position.Outranks(p))
                continue;
            visible.Add(new RoleSummary(p, IsEditable: !p.IsSystem, FlagCount: p.GrantedFlags.Count));
        }
        return visible;
    }

    public async Task<Position> CreateRoleAsync(
        Guid tenantId, Employee actor, RoleDraft draft, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (draft is null) throw new ArgumentNullException(nameof(draft));
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — rol yaradıla bilməz.");
        RequirePermission(actor, now);

        var code = CleanCode(draft.Code);
        var name = CleanName(draft.NameAz);
        if (IsSystemCode(code))
            throw new InvalidOperationException(
                $"'{code}' sistem rol kodudur — custom rol bu adı daşıya bilməz.");

        // İki-Root çoxaltmasının qarşısını almaq: yeni custom rol Root pilləsində ola bilməz.
        if (draft.EffectiveSystemRole == SystemRole.Root)
            throw new InvalidOperationException(
                "Custom rol Root pilləsində yaradıla bilməz — Root təchizatçı-yeganə hesabdır.");

        // Kamera-tipli custom rol ən aşağı prioritet-3 (CameraOperator) pilləsində ola bilər.
        if (draft.IsCameraType && (int)draft.EffectiveSystemRole > (int)SystemRole.CameraOperator)
            throw new InvalidOperationException(
                "Kamera-tipli custom rol satıcı pilləsində yaradıla bilməz — dolayı cərimə hüququ verərdi.");

        var existing = await _positions.GetByCodeAsync(TenantScope.Create(tenantId), code, ct).ConfigureAwait(false);
        if (existing is not null)
            throw new InvalidOperationException($"«{code}» kodu ilə rol artıq mövcuddur.");

        var position = new Position(
            id: Guid.NewGuid(),
            code: code,
            nameAz: name,
            effectiveSystemRole: draft.EffectiveSystemRole,
            tenantId: tenantId,
            isSystem: false,
            isCameraType: draft.IsCameraType,
            isStoreTier: draft.IsStoreTier,
            isActive: true);

        await _positions.SaveAsync(TenantScope.Create(tenantId), position, ct).ConfigureAwait(false);
        await _audit.WriteAsync("position.created", actor.Id, auditScope, ct).ConfigureAwait(false);
        return position;
    }

    public async Task DeactivateRoleAsync(
        Guid tenantId, Employee actor, Guid positionId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, now);

        var scope = TenantScope.Create(tenantId);
        var position = await _positions.GetByIdAsync(scope, positionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Rol tapılmadı.");

        // Position.Deactivate sistem rolunu bloklayır və Position.AssertMayBeEditedBy hierarchy-i yoxlayır.
        position.AssertMayBeEditedBy(actor.Position);
        position.Deactivate();

        await _positions.SaveAsync(scope, position, ct).ConfigureAwait(false);
        await _audit.WriteAsync("position.deactivated", actor.Id, scope, ct).ConfigureAwait(false);
    }

    public async Task GrantFlagAsync(
        Guid tenantId, Employee actor, Guid positionId, Permission permission, Guid subjectId,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, now);

        var scope = TenantScope.Create(tenantId);
        var position = await _positions.GetByIdAsync(scope, positionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Rol tapılmadı.");
        AssertFlagChangeAllowed(position, permission);

        // Position.Grant PermissionGuard-a delegasiya edir (hardlock, hierarchy, camera-only qatları).
        position.Grant(actor.Position, actor.Id, subjectId, permission);
        await _positions.SaveAsync(scope, position, ct).ConfigureAwait(false);
        await _audit.WriteAsync("position.flag_granted", actor.Id, scope,
            position.Id, FlagAuditReason(position, permission), ct).ConfigureAwait(false);
    }

    public async Task RevokeFlagAsync(
        Guid tenantId, Employee actor, Guid positionId, Permission permission, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, now);

        var scope = TenantScope.Create(tenantId);
        var position = await _positions.GetByIdAsync(scope, positionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Rol tapılmadı.");
        AssertFlagChangeAllowed(position, permission);

        position.Revoke(actor.Position, permission);
        await _positions.SaveAsync(scope, position, ct).ConfigureAwait(false);
        await _audit.WriteAsync("position.flag_revoked", actor.Id, scope,
            position.Id, FlagAuditReason(position, permission), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sistem vəzifəsinin matrisi oxu-yönlüdür, kataloqun bağlı siyahısı istisna olmaqla
    /// (<see cref="Position.AllowsFlagChange"/>).
    /// <para>
    /// <b>Niyə use-case-də, yalnız ekranda yox:</b> əvvəl bu qadağa YALNIZ flag matrisi
    /// pəncərəsində idi — use-case sistem vəzifəsinə istənilən flag-i yazırdı. Ekranı yan
    /// keçən istənilən çağırış (skript, gələcək ekran) «Satıcı» rolunun tərifini dəyişə
    /// bilərdi. CLAUDE.md: qayda domendə tətbiq olunur, UI yalnız onun görüntüsüdür.
    /// </para>
    /// </summary>
    private static void AssertFlagChangeAllowed(Position position, Permission permission)
    {
        if (position.AllowsFlagChange(permission)) return;
        if (position.TenantId is null)
            throw new InvalidOperationException(
                $"«{position.NameAz}» ortaq sistem şablonudur — şirkətin öz vəzifə nüsxəsi olmadan dəyişdirilə bilməz.");
        throw new InvalidOperationException(
            $"«{position.NameAz}» sistem rolunda yalnız bunlar açılıb-bağlana bilər: " +
            $"{PermissionCatalog.AdjustableOnSystemRolesNames()}. " +
            "Başqa icazə lazımdırsa yeni rol yaradın və ya işçiyə fərdi icazə verin.");
    }

    /// <summary>
    /// Audit sətrinin «Səbəb» sütunu — hansı rolun hansı icazəsi. Kod (<c>SATICI</c>) və DB açarı
    /// (<c>can_use_branch_chat</c>) yazılır, ad yox: ad dəyişə bilər, dəyişməz jurnalda isə
    /// sətir sonradan da eyni şeyi göstərməlidir.
    /// </summary>
    internal static string FlagAuditReason(Position position, Permission permission)
        => $"{position.Code}: {PermissionCatalog.DbKey(permission)}";

    private static void RequirePermission(Employee actor, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        if (!actor.HasPermission(Permission.CanManagePositions, now))
            throw new UnauthorizedAccessException("«can_manage_positions» səlahiyyəti yoxdur.");
        var role = actor.Position.EffectiveSystemRole;
        if (role != SystemRole.Root && role != SystemRole.Ceo)
            throw new UnauthorizedAccessException(
                "Rol idarəetməsi YALNIZ Root və ya CEO tərəfindən icra edilə bilər.");
    }

    private static string CleanCode(string? code)
    {
        var trimmed = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (trimmed.Length < MinRoleNameLength)
            throw new InvalidOperationException(
                $"Rol kodu minimum {MinRoleNameLength} simvol olmalıdır.");
        return trimmed;
    }

    private static string CleanName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is < MinRoleNameLength or > MaxRoleNameLength)
            throw new InvalidOperationException(
                $"Rol adı {MinRoleNameLength}..{MaxRoleNameLength} simvol aralığında olmalıdır.");
        return trimmed;
    }

    private static bool IsSystemCode(string code) =>
        Enum.TryParse<SystemRole>(code, ignoreCase: true, out _) ||
        code is "ROOT" or "CEO" or "ADMIN" or "HRADMIN" or "STOREMANAGER" or "CAMERAOPERATOR" or "SELLER";
}

public sealed record RoleDraft(
    string Code,
    string NameAz,
    SystemRole EffectiveSystemRole,
    bool IsCameraType = false,
    bool IsStoreTier = false);

public sealed record RoleSummary(Position Position, bool IsEditable, int FlagCount);
