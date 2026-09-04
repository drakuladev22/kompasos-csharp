# DATABASE_RLS_SETUP — Postgres RLS Helper & Policy Şablonu

**Kontekst.** Wave 7 Batch C — SPEC bölmə 5/7/8-də sadalanan 80 tenant-isolation policy-si
`current_tenant_id()` funksiyasını gözləyir. C# port
[`TenantScopedNpgsqlSession`](../src/KompasOS.Infrastructure/Database/TenantScopedNpgsqlSession.cs)
vasitəsilə hər açılan bağlantıda `app.tenant_id` və `app.is_master` GUC-larını doldurur.
Bu sənəd DB tərəfində qurulmalı olan helper funksiyaları və policy şablonunu təsvir edir.

Sənəd DB-nin özünü **kod ilə migrasiya etmir** (CLAUDE.md §7 — DB-ni Python quraşdırıcısı
saxlayır); burada verilmiş SQL Python installer-inin (və ya DBA-nın) əlifbası kimi qəbul olunur.

---

## 1. GUC axını (mətn diaqramı)

```
UI / login  ──▶  ICurrentActorContext.TenantId  ──▶  TenantScope.Create(...)
                                                       │
                                                       ▼
                              NpgsqlDataSource.OpenScopedAsync(scope, ct)
                                                       │
                                                       ▼
                     ┌─────────────────────────────────────────────────────┐
                     │ SELECT set_config('app.tenant_id', @tenantId, true),│
                     │        set_config('app.is_master', 'false', true)   │
                     └─────────────────────────────────────────────────────┘
                                                       │
                                                       ▼
                                    Sonrakı SELECT/INSERT/UPDATE-lər
                                                       │
                                                       ▼
                       RLS policy: USING (tenant_id = current_tenant_id()
                                          OR current_is_master())
                                                       │
                                                       ▼
                        ┌──────────────────────────────────────────┐
                        │ current_tenant_id() → app.tenant_id::uuid│
                        │ current_is_master() → app.is_master='true'│
                        └──────────────────────────────────────────┘
                                                       │
                                                       ▼
                              Session sona çatır → NpgsqlDataSource DISCARD ALL
                                                       │
                                                       ▼
                              Növbəti icarəçi üçün GUC-lar SIFIRLANIR
```

**Root (Master) axını fərqi:** `TenantScope.Root` üçün `app.tenant_id` NULL, `app.is_master`
`'true'` yazılır — policy-nin `OR current_is_master()` qolu bütün tenant-ları açır.

---

## 2. Helper funksiyalar (bir dəfə yaradılır)

> **▶ İCRA OLUNA BİLƏN FAYL: `installer/migrations/000-rls-helpers.sql`**
>
> Aşağıdakı blok İZAHDIR. Canlı bazaya tətbiq üçün həmin miqrasiya faylını
> işlədin — o, yoxlama blokunu da daşıyır (funksiyanın sadəcə mövcudluğunu
> deyil, GUC-suz halda fail-closed dəyər qaytardığını da yoxlayır).
>
> Bu DDL uzun müddət YALNIZ burada, nəsr arasında yaşadı və `installer/migrations/`
> qovluğuna düşmədi — nəticədə heç vaxt tətbiq olunmadı və ona söykənən
> `003` miqrasiyası fail-closed dayandı.

```sql
-- current_tenant_id(): app.tenant_id GUC-unu UUID-ə çevirir. Setting yoxdursa NULL qaytarır
-- (fail-closed: NULL = current_tenant_id() müqayisəsi UNKNOWN → policy sətri gizlədir).
-- STABLE: eyni statement daxilində dəfələrlə çağrıla bilər, planlayıcı optimize edir.
CREATE OR REPLACE FUNCTION public.current_tenant_id() RETURNS uuid AS $$
BEGIN
  RETURN NULLIF(current_setting('app.tenant_id', true), '')::uuid;
EXCEPTION WHEN OTHERS THEN
  -- Zədəli UUID (məs. boş sətir, format səhvi) də NULL qaytarır — fail-closed.
  RETURN NULL;
END;
$$ LANGUAGE plpgsql STABLE;

-- current_is_master(): app.is_master GUC-unun 'true' olub-olmamasını qaytarır.
-- Vendor cross-tenant əməliyyatlarının BİRDƏNBİR açarıdır — sadəcə NULL tenant deyil,
-- explicit boolean sentinel (bax TenantScopedNpgsqlSession başlığı).
CREATE OR REPLACE FUNCTION public.current_is_master() RETURNS boolean AS $$
BEGIN
  RETURN current_setting('app.is_master', true) = 'true';
EXCEPTION WHEN OTHERS THEN
  RETURN false;
END;
$$ LANGUAGE plpgsql STABLE;
```

`true` `current_setting`-in 2-ci parametri = "missing_ok" — setting ümumiyyətlə qurulmayıbsa
xəta atmır, boş sətir qaytarır. Wrapper hər bağlantı açanda doldurduğu üçün adətən boş olmur.

---

## 3. RLS policy şablonu (audit-kritik + PII-sensitive cədvəllər)

Aşağıdakı cədvəllərin hər biri üçün eyni naxış tətbiq olunur (tenant-scoped yalnız):

```sql
ALTER TABLE kompasos.<table> ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.<table>;
CREATE POLICY tenant_isolation ON kompasos.<table>
  USING (tenant_id = public.current_tenant_id() OR public.current_is_master())
  WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());
```

### 3.1 Cədvəl siyahısı

**Audit-kritik & PII sensitive:**

- `employees`
- `fines`, `fine_appeals`
- `attendance_records`, `leave_requests`
- `audit_logs`
- `support_tickets`, `support_messages`
- `sync_conflicts`
- `telegram_config`, `webhook_endpoints`
- `plugins`, `erp_servers`
- `tenant_branding`, `backup_records`, `dashboard_layouts`
- `performance_reviews`, `overtime_log`
- `executive_digest_config`
- `behavior_baselines`, `attrition_risk_scores`, `staffing_pattern_suggestions`
- `employee_documents`

### 3.2 Xüsusi hal: `positions`

`positions` cədvəli SPEC L155-ə görə HƏM sistem rollarını (`tenant_id IS NULL`), HƏM tenant-ə
xas mövqeləri saxlayır. Policy `NULL OR = current_tenant_id()` şəklində yazılır:

```sql
ALTER TABLE kompasos.positions ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.positions;
CREATE POLICY tenant_isolation ON kompasos.positions
  USING (
    tenant_id IS NULL  -- sistem rolları hamıya görünür
    OR tenant_id = public.current_tenant_id()
    OR public.current_is_master()
  )
  WITH CHECK (
    -- INSERT/UPDATE zamanı tenant_id NULL yalnız Master aktoru üçün qanunidir;
    -- adi tenant öz tenant_id-si ilə yazmalıdır.
    (tenant_id IS NULL AND public.current_is_master())
    OR tenant_id = public.current_tenant_id()
  );
```

### 3.3 Bağlantı rolu

Adi tenant sorğuları üçün DSN `service_role` yerinə **RLS-ə tabe** rol istifadə etməlidir
(məs. `authenticated` və ya öz məqsədli `kompasos_app_role`). `postgres`/`service_role`
bağlantıları RLS-i BYPASS edir — yalnız onboard və `--dump-schema` diaqnostik axınları
üçün ayrılmış DSN olmalıdır (bax [`TENANT_ISOLATION_ANALYSIS.md`](TENANT_ISOLATION_ANALYSIS.md) §2.1).

---

## 4. Batch B üçün nümunə refactor snippet

Aşağıdakı naxış Batch B mini-wave-lərində hər Supabase adapter methodunun tipik dəyişikliyidir.
Cari kod (Batch B-yə qədər):

```csharp
public async Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default)
{
    var source = await EnsurePgSourceAsync(ct);
    await using var conn = await source.OpenConnectionAsync(ct);
    await using var cmd = new NpgsqlCommand("SELECT ... FROM kompasos.fines WHERE id = @id", conn);
    cmd.Parameters.AddWithValue("@id", fineId);
    // ...
}
```

Batch B-dən sonra (metod imzasına `TenantScope scope` daxil olur, açılış
`OpenScopedAsync`-ə keçir):

```csharp
public async Task<Fine?> GetByIdAsync(TenantScope scope, Guid fineId, CancellationToken ct = default)
{
    var source = await EnsurePgSourceAsync(ct);
    await using var session = await source.OpenScopedAsync(scope, ct);
    // Adapter SQL-i də tenant_id = @t filtrini AÇIQ saxlayır (RLS ikinci qat — birinci qat
    // repo-nun WHERE-i, bax TENANT_ISOLATION_ANALYSIS.md §8 üç qatlı müdafiə).
    await using var cmd = new NpgsqlCommand(
        "SELECT ... FROM kompasos.fines WHERE id = @id AND tenant_id = @tenantId",
        session.Connection);
    cmd.Parameters.AddWithValue("@id", fineId);
    cmd.Parameters.AddWithValue("@tenantId", scope.TenantId);
    // ...
}
```

Diqqət:
- `await using var session` — dispose çağırılanda bağlantı hovuza qayıdır və `DISCARD ALL`
  ilə GUC-lar sıfırlanır.
- Repo hələ də `WHERE tenant_id = @tenantId` yazır — RLS policy-si defense-in-depth üçün
  paralel işləyir, biri sındıqda digəri tutur.
- `scope.IsRoot` halında `WHERE tenant_id = @tenantId` sətri Master üçün nəticə boş qaytarar
  — bu, Master-tier oxumalar üçün ayrıca metod tələb edir (bax `IVendorReadReplica` planı,
  TENANT_ISOLATION_ANALYSIS.md §5.3).

---

## 5. Yoxlama SQL-ləri (dev/CI diaqnostikası)

```sql
-- 1. Helper funksiyaları quraşdırılıb?
SELECT proname FROM pg_proc
 WHERE proname IN ('current_tenant_id', 'current_is_master')
   AND pronamespace = 'public'::regnamespace;

-- 2. RLS aktivdir?
SELECT tablename, rowsecurity FROM pg_tables
 WHERE schemaname = 'kompasos' AND rowsecurity = true
 ORDER BY tablename;

-- 3. Cari session GUC-ları (bağlantı açıqkən icra edin):
SELECT current_setting('app.tenant_id', true) AS tenant_id,
       current_setting('app.is_master', true) AS is_master;
```

---

## 6. Test strategiyası

- **Unit səviyyəsi:** `TenantScopedNpgsqlSessionTests` (opt-in, `KOMPASOS_TEST_PG_DSN`) — set
  edilmiş GUC-ların `current_setting`-də görünməsi.
- **Integration (Wave 7 Batch C tamamlanan iterasiya):** Testcontainers Postgres qaldırılır,
  SPEC miqrasiyaları tətbiq olunur, iki fərqli `TenantScope` ilə eyni sorğu edilir → fərqli
  nəticə qaytarmalıdır (cross-tenant leakage test).

Cari repo-da Testcontainers hələ paketlənməyib — Batch C-nin son mini-wave-i onu qaldıracaq.
