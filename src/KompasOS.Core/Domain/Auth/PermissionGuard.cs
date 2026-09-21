namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.3 və 2.4 — icazə vermə/geri alma qaydaları.
/// Bu, App-səviyyəli qapıdır; DB-də paralel olaraq `enforce_permission_hardlock()` trigger-i işləyir.
/// İkitərəfli müdafiə mütləq lazımdır: burada uğur qaytarsaq belə, DB rədd edə bilər (etibarlı çıxış).
/// <para>
/// Python qarşılığı: <c>application/use_cases/permission_guards.py</c>
/// (<c>PermissionHierarchyGuardUseCase.assert_allowed</c>) + <c>PermissionFlag.assert_grantable_to</c>.
/// </para>
/// </summary>
public static class PermissionGuard
{
    /// <summary>
    /// Y-03 — fərdi override tətbiq etmək üçün lazım olan flag
    /// (Python <c>permission_guards.CONTROL_PERMISSIONS_FLAG</c>).
    /// </summary>
    public const Permission ControlPermissionsFlag = Permission.CanControlUserPermissions;

    /// <summary>
    /// Aktor hədəfə permission verə bilər? — YALNIZ rol-defoltu ilə (override oxunmayıb).
    /// <para>
    /// <b>Bu overload tam məlumat DAŞIMIR:</b> aktorun fərdi <c>GRANT</c>/<c>DENY</c>
    /// override-ları nəzərə alınmır, yəni Y-02 qapısı yalnız rol-defoltu səviyyəsində
    /// işləyir. Override oxuya bilən hər yer (<c>SupabasePermissionService</c>)
    /// <see cref="CanGrant(SystemRole, System.Guid, SystemRole, System.Guid, Permission, EffectivePermissionSet)"/>
    /// çağırmalıdır. Saf in-memory domen əməliyyatları (<c>Position.Grant</c>) üçün bu
    /// overload qəsdən saxlanılır.
    /// </para>
    /// </summary>
    public static GrantDecision CanGrant(
        SystemRole actorRole,
        System.Guid actorId,
        SystemRole targetRole,
        System.Guid targetId,
        Permission permission)
        => CanGrant(actorRole, actorId, targetRole, targetId, permission,
            EffectivePermissionSet.FromRoleDefaults(actorRole));

    /// <summary>
    /// Aktor hədəfə permission verə bilər?
    /// Aşağıdakı bütün şərtlər ödənməlidir (Python <c>assert_allowed</c> ilə EYNİ sıra):
    /// <list type="number">
    /// <item>Aktor icazələri idarə edə bilir (Y-03: Root/CEO xaricində
    ///   <c>can_control_user_permissions</c> aktorda EFFEKTİV olmalıdır).</item>
    /// <item>Aktor öz-özünə vermir (Self-Escalation Guard).</item>
    /// <item>Aktor hədəfdən STRICT yuxarı pillədədir (RoleGuard.CanActOn).</item>
    /// <item>Aktor həmin flag-i verməyə uyğun hardlock səviyyəsindədir; Delegable/None üçün
    ///   flag aktorda EFFEKTİV olmalıdır (Y-02, Python <c>_assert_actor_owns_flag</c>).</item>
    /// <item>Hədəf rol həmin hardlock səviyyəsini tuta bilir.</item>
    /// <item>SEC-001 vəzifə ayrılığının DÖRD qaydası (aşağıda, metodun içində):
    ///   anti-fraud→store-tier qadağası, kamera-qadağan flag, yalnız-kamera flag və
    ///   cüt nəzarət təsdiqinin öz-özünü təsdiqləmə qadağası.</item>
    /// </list>
    /// </summary>
    /// <param name="actorPermissions">
    /// Aktorun EFFEKTİV icazə vəziyyəti (DENY &gt; GRANT &gt; rol-defolt).
    /// <see cref="EffectivePermissionSet.Role"/> <paramref name="actorRole"/> ilə eyni olmalıdır.
    /// </param>
    public static GrantDecision CanGrant(
        SystemRole actorRole,
        System.Guid actorId,
        SystemRole targetRole,
        System.Guid targetId,
        Permission permission,
        EffectivePermissionSet actorPermissions)
    {
        if (actorPermissions is null)
            return GrantDecision.Denied("NoActorContext",
                "Aktorun icazə konteksti verilməyib — qərar fail-closed rədd edilir.");

        var structural = CheckStructuralGates(actorRole, actorId, targetRole, targetId, actorPermissions);
        if (structural is not null) return structural;

        // Senior review #23 fix: naməlum enum dəyəri (legacy DB, migration mid-flight) →
        // uncaught KeyNotFoundException → UI crash. Fail-closed Denied ilə əvəz olunur.
        if (!PermissionCatalog.ByPermission.TryGetValue(permission, out var descriptor))
            return GrantDecision.Denied("UnknownPermission", $"Naməlum icazə: {permission}");

        // Hardlock (aktor tərəfi): kim verə bilər?
        var actorHardlock = CheckActorHardlock(actorRole, descriptor.Hardlock);
        if (actorHardlock is not null) return actorHardlock;

        // Y-02: Delegable/None üçün aktor flag-i ÖZÜ DAŞIMALIDIR.
        //
        // Əvvəl burada `descriptor.DefaultRoles.Contains(actorRole)` yazılırdı — STATİK
        // kataloq. Python `_assert_actor_owns_flag` isə `actor.has_permission(code, now)`
        // oxuyur, yəni fərdi DENY qapını BAĞLAYIR, fərdi GRANT isə AÇIR. Root istisnadır
        // (Python-da da: `if actor_role is SystemRole.ROOT: return`).
        if (descriptor.Hardlock is HardlockLevel.Delegable or HardlockLevel.None
            && actorRole != SystemRole.Root
            && !actorPermissions.Has(permission))
        {
            return GrantDecision.Denied("FlagNotOwned",
                "SELF-ESCALATION GUARD: bu flag aktorda aktiv deyil — özündə olmayan " +
                "icazəni başqasına verə bilməz.");
        }

        // Hardlock (hədəf tərəfi): kim tuta bilər?
        //
        // FIX: əvvəl burada YALNIZ RootOnly və RootCeo üçün yoxlama vardı; `Delegable`
        // hədəf tərəfdən HEÇ YOXLANMIRDI. Nəticədə
        // `CanGrant(Root, rootId, Seller, sellerId, <Delegable flag>)` → Allowed,
        // yəni Root bir Satıcıya Delegable səviyyəli idarəetmə flag-i verə bilirdi.
        // `HardlockLevelExtensions.Allows` (Python `HardlockLevel.allows` portu) məhz bu
        // yoxlama üçün yazılmışdı, amma layihədə heç yerdən çağırılmırdı.
        //
        // Mövcud reason kodları (RootOnlyTarget / RootCeoTarget) qəsdən saxlanılır —
        // UI və testlər onlara istinad edir; yalnız çatışmayan Delegable qolu əlavə olunur.
        if (!descriptor.Hardlock.Allows(targetRole))
        {
            return descriptor.Hardlock switch
            {
                HardlockLevel.RootOnly => GrantDecision.Denied("RootOnlyTarget",
                    "ROOT_ONLY flag yalnız Root tərəfindən tutula bilər."),
                HardlockLevel.RootCeo => GrantDecision.Denied("RootCeoTarget",
                    "ROOT_CEO flag yalnız Root və CEO tərəfindən tutula bilər."),
                HardlockLevel.Delegable => GrantDecision.Denied("DelegableTarget",
                    "DELEGABLE flag yalnız Root, CEO və Admin tərəfindən tutula bilər."),
                _ => GrantDecision.Denied("HardlockTarget",
                    $"{descriptor.Hardlock} səviyyəli flag {targetRole} roluna verilə bilməz."),
            };
        }

        // ─────────────────── anti-fraud vəzifə ayrılığı (SEC-001) ───────────────────
        //
        // K-05 düzəlişi: əvvəl BURADA yalnız BİR qayda vardı (`IsCameraOnly` + store-tier)
        // və o, əslində Python-un `is_anti_fraud` qaydası idi. Digər İKİ qayda
        // (`is_camera_only`-nin «yalnız kamera» tərəfi və `excludes_camera_role`) C#-da
        // ÜMUMİYYƏTLƏ YOX idi. Nəticə: cəriməni YARADAN kamera operatoruna
        // `can_publish_fines` verilə bilirdi — yəni o, öz yazdığı cəriməni özü nəşr edirdi.
        //
        // Qaydalar Python `PermissionFlag.assert_grantable_to` ilə eyni sıradadır.

        var targetIsCamera = targetRole.IsCameraType();

        // 1) Anti-fraud flag mağaza-pilləli rola heç vaxt verilmir.
        if (descriptor.IsAntiFraud && targetRole.IsStoreTier())
        {
            return GrantDecision.Denied("AntiFraud",
                "Anti-fraud flag Mağaza Meneceri/Satıcı rolunda ola bilməz — vəzifə ayrılığı.");
        }

        // 2) Kamera rolundan QADAĞAN flag kamera-tipli rola verilmir.
        if (descriptor.ExcludesCameraRole && targetIsCamera)
        {
            return GrantDecision.Denied("ExcludesCameraRole",
                "Bu flag kamera-tipli rola verilə bilməz — cəriməni YARADAN ilə TƏSDİQ EDƏN " +
                "eyni şəxs ola bilməz (SEC-001).");
        }

        // 3) Yalnız-kamera flag qeyri-kamera rola verilmir — ROOT İSTİSNADIR.
        //
        // ═══ ROOT İSTİSNASI (sahibin qərarı, 2026-09-21) ═══
        //
        // NƏ SINMIŞDI: bu qayda Root-u da bloklayırdı və nəticədə sistem sahibi ÜÇ ekranı
        // — «Cərimə ver», «Qayıdış Təsdiqi», «Gəliş Təsdiq Növbəsi» — ÜMUMİYYƏTLƏ AÇA
        // BİLMİRDİ. QA rol gəzintisində ölçüldü: Root 69 marşrutdan 66-sını görürdü,
        // kamera operatoru isə həmin üçünü görən yeganə rol idi.
        //
        // NİYƏ İSTİSNA HAQLIDIR: sənədləşdirilmiş zəmanət (CLAUDE.md §5 və DB-dəki BİRİNCİ
        // qayda) belədir — «anti-fraud flag `StoreManager`/`Satıcı`-ya heç vaxt verilmir».
        // Root orada YOXDUR. Yəni bu qaydanın Root-u tutması tətbiqin sənəddən GENİŞ
        // olması idi, zəmanətin özü deyil. Mağaza-pilləli rollar aşağıdakı 1-ci qayda ilə
        // (və DB-də eyni qayda ilə) ƏVVƏLCƏDƏN bloklanır — o toxunulmadı.
        //
        // NƏYİN QARŞISINI ALMIR (açıq qeyd): Root artıq `can_publish_fines` daşıyır, indi
        // `can_issue_fines` də ala bilər — yəni Root öz yazdığı cəriməni özü nəşr edə
        // bilər. Root üçün bu, onsuz da mövcud vəziyyətdir (DB keçidi, break-glass,
        // hardlock hamısı ondadır); yeganə nəzarət audit jurnalıdır və hər addım oraya
        // yazılır. Kamera-YARADAN / kamera-TƏSDİQLƏYƏN ayrılığı (2-ci və 4-cü qaydalar)
        // DƏYİŞMƏDİ.
        if (descriptor.IsCameraOnly && !targetIsCamera && targetRole != SystemRole.Root)
        {
            return GrantDecision.Denied("CameraOnly",
                "Bu flag yalnız kamera-tipli rollarda (və sistem sahibi Root-da) ola bilər.");
        }

        // 4) SEC-001 xüsusi qaydası: override YARADAN rol onu TƏSDİQLƏYƏ bilməz.
        //    Bu, flag metadatasından ÇIXMIR (bazada `excludes_camera_role = false`) —
        //    qayda Python-da da kodda yaşayır, ona görə burada açıq yazılır.
        if (permission == Permission.CanApproveDualControlOverride && targetIsCamera)
        {
            return GrantDecision.Denied("DualControlSelfApproval",
                "Kamera-tipli rol cüt nəzarət təsdiqini daşıya bilməz — operator öz " +
                "override-ını özü təsdiqləyərdi (SEC-001).");
        }

        return GrantDecision.Allowed;
    }

    /// <summary>
    /// Y-09 — icazənin GERİ ALINMASI (fərdi <c>DENY</c> sətri). Vermə ilə asimmetrikdir və
    /// asimmetriya QƏSDƏNDİR; aşağıda hər fərqin səbəbi yazılıb.
    ///
    /// <para>
    /// <b>PROBLEM (Y-09):</b> <c>SupabasePermissionService.RevokePermissionAsync</c> yalnız
    /// <see cref="RoleGuard.CanActOn"/> yoxlayırdı — hardlock qapısı ÜMUMİYYƏTLƏ yox idi.
    /// Nəticədə Admin <c>can_manage_break_glass</c> (ROOT_ONLY) üçün HR Admin-ə <c>DENY</c>
    /// sətri yaza bilirdi: Root olmayan aktor ROOT_ONLY flag-in vəziyyətini dəyişirdi.
    /// </para>
    ///
    /// <para><b>Vermədən NƏYİ ÖTÜRÜR və NİYƏ:</b></para>
    /// <list type="bullet">
    /// <item><b>Hədəf tərəfi hardlock</b> — ötürülür. Hədəfin flag-i TUTA bilib-bilməməsi
    ///   geri almada mənasızdır (flag onsuz da onda qalmayacaq).</item>
    /// <item><b>Anti-fraud/kamera qaydaları</b> — ötürülür. Əks halda qanunsuz yolla
    ///   (legacy sətir, birbaşa DB yazısı) Mağaza Menecerinə düşmüş anti-fraud flag-i HEÇ
    ///   KİM geri ala BİLMƏZDİ — qapı təhlükəsizliyi artırmaq əvəzinə pozuntunu
    ///   dondurardı. Python da <c>_assert_flag_grantable_to_subject</c>-i DENY-də atlayır.</item>
    /// <item><b>«Flag aktorda var?» qaydası</b> — ötürülür. Python
    ///   <c>_assert_actor_owns_flag</c> açıq şəkildə DENY-də atlanır: icazəni geri almaq
    ///   səlahiyyət ARTIRMASI deyil.</item>
    /// </list>
    ///
    /// <para><b>PYTHON İLƏ FƏRQ (qəsdən):</b> aktor tərəfi hardlock ladder-i (ROOT_ONLY →
    /// yalnız Root, ROOT_CEO → yalnız Root/CEO) BURADA TƏTBİQ EDİLİR, Python-da isə DENY
    /// yolunda heç bir hardlock yoxlaması yoxdur. Python-un davranışı deadlock vektorudur
    /// (Y-09) və <c>DeadlockCriticalFlags</c> siyahısı məhz bu sinif problemi üçün mövcuddur.
    /// Bu fərq raportda açıq göstərilib.</para>
    /// </summary>
    public static GrantDecision CanRevoke(
        SystemRole actorRole,
        System.Guid actorId,
        SystemRole targetRole,
        System.Guid targetId,
        Permission permission,
        EffectivePermissionSet actorPermissions)
    {
        if (actorPermissions is null)
            return GrantDecision.Denied("NoActorContext",
                "Aktorun icazə konteksti verilməyib — qərar fail-closed rədd edilir.");

        var structural = CheckStructuralGates(actorRole, actorId, targetRole, targetId, actorPermissions);
        if (structural is not null) return structural;

        if (!PermissionCatalog.ByPermission.TryGetValue(permission, out var descriptor))
            return GrantDecision.Denied("UnknownPermission", $"Naməlum icazə: {permission}");

        var actorHardlock = CheckActorHardlock(actorRole, descriptor.Hardlock);
        if (actorHardlock is not null) return actorHardlock;

        return GrantDecision.Allowed;
    }

    // ─────────────────────────── ortaq qapılar ─────────────────────────── //

    /// <summary>
    /// Vermə və geri almada EYNİ olan üç struktur qapısı: control-flag, self, iyerarxiya.
    /// <c>null</c> = keçdi.
    /// </summary>
    private static GrantDecision? CheckStructuralGates(
        SystemRole actorRole,
        System.Guid actorId,
        SystemRole targetRole,
        System.Guid targetId,
        EffectivePermissionSet actorPermissions)
    {
        // Y-03 — Python `_assert_actor_may_manage_permissions`. C#-da bu qayda ÜMUMİYYƏTLƏ
        // yox idi: flag-i olmayan Admin `GrantPermissionAsync` çağıranda yalnız iyerarxiya
        // və hardlock yoxlanır, əməliyyat uğurla keçirdi.
        if (actorRole != SystemRole.Root && actorRole != SystemRole.Ceo
            && !actorPermissions.Has(ControlPermissionsFlag))
        {
            return GrantDecision.Denied("MissingControlFlag",
                "«can_control_user_permissions» flag-i olmadan başqasının icazələrini " +
                "dəyişmək olmaz.");
        }

        if (RoleGuard.IsSelfEscalation(actorId, targetId))
            return GrantDecision.Denied("SelfEscalation", "Aktor öz-özünə flag verə bilməz.");

        if (!RoleGuard.CanActOn(actorRole, targetRole))
            return GrantDecision.Denied("Hierarchy", "Aktor hədəfdən strict yuxarı pillədə deyil.");

        return null;
    }

    /// <summary>Hardlock-un AKTOR tərəfi: kim bu flag-ə ümumiyyətlə toxuna bilər. <c>null</c> = keçdi.</summary>
    private static GrantDecision? CheckActorHardlock(SystemRole actorRole, HardlockLevel hardlock)
        => hardlock switch
        {
            HardlockLevel.RootOnly when actorRole != SystemRole.Root =>
                GrantDecision.Denied("RootOnly", "Yalnız Root verə bilər (CEO belə bacarmır)."),
            HardlockLevel.RootCeo when actorRole != SystemRole.Root && actorRole != SystemRole.Ceo =>
                GrantDecision.Denied("RootCeo", "Yalnız Root və CEO verə bilər."),
            _ => null,
        };

    /// <summary>
    /// Rol-un defolt flag dəstində müəyyən flag var?
    /// Naməlum rol (legacy DB / yarımçıq miqrasiya) → <c>false</c> (fail-closed):
    /// əvvəl birbaşa indexer KeyNotFoundException atırdı və çağıran yerdə crash olurdu.
    /// </summary>
    public static bool HasDefault(SystemRole role, Permission permission)
        => PermissionCatalog.DefaultsByRole.TryGetValue(role, out var defaults)
           && defaults.Contains(permission);
}

public sealed record GrantDecision(bool IsAllowed, string ReasonCode, string Message)
{
    public static readonly GrantDecision Allowed = new(true, "Allowed", string.Empty);
    public static GrantDecision Denied(string code, string message) => new(false, code, message);
}
