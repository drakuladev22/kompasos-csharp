# CSHARP-2: RBAC, İYERARXİYA, 64 PERMİSSİON-FLAG, HARDLOCK

CSHARP-1 tamamlandıqdan sonra bu promptu işlət. Mənbə-həqiqət:
`docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` Faza 2 (RBAC).

===============================================================================
QIRMIZI XƏTT
===============================================================================
CSHARP-1-dəki layihə strukturuna TOXUNMA. `KompasOS.Core`-a əlavə et.

===============================================================================
FAZA 1 — ROL İYERARXİYASI
===============================================================================
`KompasOS.Core/Domain/Auth/` qovluğunda:

```csharp
public enum UserRole
{
    Root = 0,           // Developer/Vendor — tək, mütləq üst
    CEO = 1,            // Müştəri sahibi
    Admin = 2,
    HR_Admin = 3,
    StoreManger = 3,    // eyni pillə, fərqli funksiya
    CameraOperator = 3,
    Seller = 4
}
```

**İYERARXİYA QAYDALARI (SPEC Faza 2-dən, DƏQİQ):**
- Hər rol YALNIZ ÖZ PİLLƏSİNDƏN AŞAĞI olanlara flag verə bilər
- Eyni pillə bir-birinə flag VERƏ BİLMƏZ
- CEO-nun Root-a HEÇ BİR flag verə bilməməsi mütləqdir
- `RoleGuard` sinfi: `CanActor(actorRole, targetRole)` →
  `actorRole < targetRole` (STRICT, `<=` yox)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 2 — 64 PERMİSSİON-FLAG (TAM, HAMISI)
===============================================================================
SPEC-in RBAC bölməsindəki BÜTÜN 64 `can_*` flag-i `enum Permissions`-da
topla. Sonra hər rol üçün DEFOLT flag-dəsti `Dictionary<UserRole,
HashSet<Permissions>>` kimi. SPEC-dən dəqiq köçür, İCAD ETMƏ.

```csharp
public enum Permissions
{
    CanManagePermissions,       // ROOT_ONLY
    CanManageSystemLimits,      // ROOT_ONLY
    CanSwitchDb,                // ROOT_ONLY
    // ... HAMISI, biri belə buraxılmasın
}
```

**DAYAN, tam siyahını göstər, SPEC-dəki sayla uyğun olduğunu təsdiqlə.**

===============================================================================
FAZA 3 — HARDLOCK-LAR (DB + APP SƏVİYYƏSİ)
===============================================================================
SPEC-dəki 8 `ROOT_ONLY` flag-i + digər hardlock-ları tətbiq et:

1. **App-səviyyəsi:** `PermissionGuard.CanGrant(actor, target, permission)`
   → `ROOT_ONLY` flag-lər YALNIZ Root tərəfindən verilərsə `true`, əks
   halda `false` (heç bir istisna YOX, CEO belə verə bilməz).
2. **DB-səviyyəsi (Supabase):** SPEC Faza 2-dəki `enforce_*` PostgreSQL
   funksiyalarını C#-dan çağıran, yoxlayan test-metodu yaz — bu
   funksiyalar Python-da idi, C#-da da EYNI DB-funksiyalara etibar edir
   (DB dəyişmir, yalnız tətbiq dəyişir).
3. **Anti-fraud hardlock-lar:** `can_verify_returns`, `can_override_
   return_time`, `can_issue_fines`, `can_approve_dual_control_override` —
   heç vaxt Mağaza Meneceri/Satıcıya verilə bilməz, bu, app-kodunda
   `if` ilə yox, `PermissionGuard`-da sistemli tətbiq edilir.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — PERMİSSİON SERVİSİ
===============================================================================
`KompasOS.Core/Interfaces/IPermissionService.cs`:
```csharp
Task<bool> HasPermissionAsync(Guid userId, Permissions permission);
Task<bool> CanGrantAsync(Guid actorId, Guid targetId, Permissions permission);
Task GrantPermissionAsync(Guid actorId, Guid targetId, Permissions permission);
Task RevokePermissionAsync(Guid actorId, Guid targetId, Permissions permission);
```

`KompasOS.Infrastructure/Database/SupabasePermissionService.cs` —
implementasiya: Supabase-dəki `user_permission_overrides` cədvəlindən
oxuma, `PermissionGuard` yoxlamalarını çağırma, audit-log-a yazma.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — TESTLƏR
===============================================================================
`KompasOS.Core.Tests/PermissionTests.cs` — SPEC-dəki hər qaydanı test et:
- Root CEO-ya flag verə bilir ✓
- CEO Root-a flag verə bilmir ✗
- Eyni pillə bir-birinə verə bilmir ✗
- ROOT_ONLY flag-i CEO vermeye cəhd etsə rədd olunur ✗
- Anti-fraud hardlock-ları ✗ (ən azı 5 test)
- `RoleGuard.CanActor` bütün kombinasiyalar üçün

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
