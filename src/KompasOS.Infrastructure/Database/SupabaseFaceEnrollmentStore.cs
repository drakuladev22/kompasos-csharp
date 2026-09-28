using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatının POSTGRES saxlayıcısı
/// (<c>kompasos.employees.face_embedding</c> + <c>face_enrolled_at</c>).
///
/// <para>
/// <b>Nə sınmışdı:</b> qeydiyyatın yazılacağı yer ÜMUMİYYƏTLƏ yox idi — kadr toplama
/// servisi vektoru hesablayıb qaytarır, sonra vektor sadəcə itirdi. Üz qapısı isə
/// «etalon vektor yoxdur» görüb hər kəs üçün <c>NotApplicable</c> qaytarırdı.
/// </para>
///
/// <para>
/// <b>Vektor ŞİFRƏLƏNMİŞ saxlanılır</b> (<see cref="SecretCipher"/>, AES-256-GCM; açar
/// DPAPI ilə qorunmuş fayldadır və DB-yə heç vaxt düşmür). Biometrik şablon parol
/// deyil — sızsa dəyişdirilə bilməz, ona görə plain-text saxlamaq variant deyil.
/// </para>
///
/// <para>
/// <b>Sxem qoşa yazmağı MƏCBUR EDİR:</b> <c>chk_employee_face_enrollment_pair</c>
/// <c>(face_embedding IS NULL) = (face_enrolled_at IS NULL)</c> tələb edir — bir sütunu
/// yazıb digərini unutmaq DB tərəfindən rədd olunur. UPDATE hər ikisini birlikdə yazır.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseFaceEnrollmentStore
    : TenantScopedRepositoryBase, IFaceEnrollmentWriter, IFaceEnrollmentDirectory
{
    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseFaceEnrollmentStore> _log;

    public SupabaseFaceEnrollmentStore(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseFaceEnrollmentStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _cipher = cipher ?? throw new ArgumentNullException(nameof(cipher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(string operation, CancellationToken ct)
    {
        // Y-15: mərkəzi hovuz — per-repozitoriya NpgsqlDataSource Supabase pooler sessiya
        // limitini tükədirdi.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        return src ?? throw new InvalidOperationException(
            $"Postgres bağlantısı konfiqurasiya olunmayıb — {operation} əməliyyatı yerinə yetirilmədi.");
    }

    // ─────────────────────────── YAZI ─────────────────────────── //

    public async Task SaveAsync(
        TenantScope scope, Guid employeeId, float[] embedding, DateTimeOffset enrolledAt,
        CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        if (embedding is null || embedding.Length == 0)
            throw new ArgumentException("Etalon vektor boş ola bilməz.", nameof(embedding));

        var src = await RequireSourceAsync("üz qeydiyyatının yazılması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.employees
               SET face_embedding         = @vec,
                   face_enrolled_at       = @at,
                   -- Yeni etalon vektor köhnə uyğunsuzluq sayğacını da SIFIRLAYIR: sayğac
                   -- ARTIQ MÖVCUD OLMAYAN vektora aid idi və onu saxlamaq işçini keçmiş
                   -- qeydiyyatın səhvlərinə görə kilidli saxlayardı.
                   face_mismatch_attempts = 0,
                   face_locked_until      = NULL,
                   updated_at             = now()
             WHERE id = @e
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);

        cmd.Parameters.Add("@vec", NpgsqlDbType.Text).Value = _cipher.Encrypt(Serialize(embedding));
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = enrolledAt.ToUniversalTime();
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            // Sükutla uğur QAYTARILMIR: admin qeydiyyatı bitmiş sayar, işçi isə növbəti
            // girişdə yenə qeydiyyatsız görünərdi.
            throw new InvalidOperationException(
                $"Üz qeydiyyatı yazılmadı: {employeeId} işçisi bu kirayəçidə tapılmadı.");
    }

    public async Task<DateTimeOffset?> GetEnrolledAtAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("üz qeydiyyatı tarixinin oxunması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT face_enrolled_at
              FROM kompasos.employees
             WHERE id = @e
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is DateTime dt ? new DateTimeOffset(dt, TimeSpan.Zero)
             : value is DateTimeOffset dto ? dto.ToUniversalTime()
             : null;
    }

    /// <summary>
    /// Etalon vektoru deşifrə edib qaytarır. Deşifrə ALINMASA <c>null</c> qaytarılır və
    /// CRITICAL loglanır — açar rotasiyasından sonra oxunmayan vektor «qeydiyyat yoxdur»
    /// kimi davranır (fail-closed: üz qapısı açılmır, doğrulama uğursuz olur), lakin səbəb
    /// jurnalda görünür.
    /// </summary>
    public async Task<float[]?> GetEmbeddingAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("etalon üz vektorunun oxunması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT face_embedding
              FROM kompasos.employees
             WHERE id = @e
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        var raw = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        if (string.IsNullOrWhiteSpace(raw)) return null;

        try
        {
            return Deserialize(_cipher.Decrypt(raw));
        }
        catch (Exception ex)
        {
            // Əvvəl burada `return null` idi və şərh «fail-closed davranacaq» deyirdi — AMMA `null`
            // yuxarıda «qeydiyyat yoxdur» deməkdir və qapı NotApplicable ilə AÇILIRDI. Açar DPAPI
            // ilə hər kompüterin özünündür, yəni ikinci kompüterdə bu, istisna deyil, qayda idi
            // (canlı QA, 2026-09-28). Ayrı istisna → FaceVerificationService Blocked qaytarır.
            _log.LogCritical(ex,
                "FACE_EMBEDDING_UNREADABLE employee={Emp} — şifrələnmiş etalon vektor açıla bilmədi " +
                "(açar başqa kompüterindir və ya dəyişib). Üz doğrulaması bu işçi üçün BLOKLANIR.",
                employeeId);
            throw new FaceControl.FaceReferenceUnreadableException(employeeId, ex);
        }
    }

    // ─────────────────────────── OXU ─────────────────────────── //

    public async Task<IReadOnlyList<UnenrolledEmployee>> ListUnenrolledAsync(
        TenantScope scope, DateOnly? hiredBefore = null, int limit = 500,
        CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("qeydiyyatsız işçilərin oxunması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // Möhlət kəsimi SQL-dədir: qayda bütün heyəti yaddaşa çəkib sonra 99%-ni atmamalıdır.
        // `hire_date IS NULL` sətirləri kəsimə DÜŞMÜR (tarixi bilinməyən işçini «gecikmiş»
        // saymırıq), lakin kəsim verilməyəndə — admin ekranı üçün — hamısı qayıdır.
        await using var cmd = new NpgsqlCommand(@"
            SELECT e.id, COALESCE(e.store_id, '00000000-0000-0000-0000-000000000000'::uuid),
                   TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')),
                   e.hire_date
              FROM kompasos.employees e
             WHERE e.is_active = TRUE
               AND e.face_embedding IS NULL
               AND (@t::uuid IS NULL OR e.tenant_id = @t)
               AND (@cutoff::date IS NULL OR (e.hire_date IS NOT NULL AND e.hire_date < @cutoff))
             ORDER BY e.hire_date NULLS LAST, 3
             LIMIT @lim", session.Connection);

        AddTenant(cmd, scope);
        cmd.Parameters.Add("@cutoff", NpgsqlDbType.Date).Value =
            hiredBefore is { } d ? d : (object)DBNull.Value;
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 2000);

        var rows = new List<UnenrolledEmployee>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new UnenrolledEmployee(
                EmployeeId: r.GetGuid(0),
                StoreId: r.GetGuid(1),
                FullName: r.IsDBNull(2) || string.IsNullOrWhiteSpace(r.GetString(2))
                    ? r.GetGuid(0).ToString()
                    : r.GetString(2),
                HireDate: r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3)));
        }
        return rows;
    }

    public async Task<IReadOnlyList<EnrolledEmployee>> ListEnrolledAsync(
        TenantScope scope, int limit = 500, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("qeydiyyatlı işçilərin oxunması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT e.id, COALESCE(e.store_id, '00000000-0000-0000-0000-000000000000'::uuid),
                   TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')),
                   e.face_enrolled_at
              FROM kompasos.employees e
             WHERE e.is_active = TRUE
               AND e.face_enrolled_at IS NOT NULL
               AND (@t::uuid IS NULL OR e.tenant_id = @t)
             ORDER BY e.face_enrolled_at
             LIMIT @lim", session.Connection);

        AddTenant(cmd, scope);
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 2000);

        var rows = new List<EnrolledEmployee>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new EnrolledEmployee(
                EmployeeId: r.GetGuid(0),
                StoreId: r.GetGuid(1),
                FullName: r.IsDBNull(2) || string.IsNullOrWhiteSpace(r.GetString(2))
                    ? r.GetGuid(0).ToString()
                    : r.GetString(2),
                EnrolledAt: r.GetFieldValue<DateTimeOffset>(3).ToUniversalTime()));
        }
        return rows;
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary>
    /// Vektor «R» formatında (round-trip) seriallaşdırılır: <c>float.ToString()</c> defoltu
    /// dəqiqliyi İTİRİR və oxşarlıq hesabı sükutla sürüşərdi. Ayırıcı vergüldür, mədəniyyət
    /// isə invariant — operatorun regional parametri vektoru pozmamalıdır.
    /// </summary>
    internal static string Serialize(float[] embedding)
        => string.Join(',', embedding.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    internal static float[] Deserialize(string raw)
        => raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
              .Select(p => float.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture))
              .ToArray();
}
