using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 / Y-10 — üz vəziyyətinin POSTGRES saxlayıcısı (<see cref="IFaceState"/>).
///
/// <para>
/// <b>Nə sınmışdı:</b> istehsalat DI-sində <c>InMemoryFaceState</c> qeyd edilmişdi — yəni
/// bütün üz vəziyyəti RAM-da yaşayırdı. Praktik nəticəsi ikiqat idi:
/// <list type="number">
///   <item>etalon vektor heç yerə yazılmırdı, ona görə HEÇ KİM qeydiyyatlı sayılmırdı və üz
///   qapısı hər kəs üçün «tətbiq olunmur» qaytarırdı;</item>
///   <item>uyğunsuzluq sayğacı və kilid müddəti proqram YENİDƏN BAŞLADILDIQDA sıfırlanırdı —
///   yəni kilidi aşmaq üçün tətbiqi bağlayıb açmaq kifayət idi.</item>
/// </list>
/// İkincisi kilid mexanizmini bütövlükdə mənasız edirdi.
/// </para>
///
/// <para>
/// <b>Sayğac artımı ATOMİKDİR</b> (<c>face_mismatch_attempts + 1</c> tək UPDATE-də,
/// <c>RETURNING</c> ilə oxunur). «Oxu → artır → yaz» forması iki paralel cəhddə eyni dəyəri
/// oxuyub eyni dəyəri yazardı: iki uğursuz cəhd bir sayılardı və kilid həddi heç vaxt
/// çatmazdı.
/// </para>
///
/// <para>
/// <b>Gündəlik sayğac saxlanılmır — və bu qəsdəndir.</b> Canlı sxemdə belə sütun yoxdur;
/// gün ərzindəki uğursuzluqlar <c>face_verification_log</c>-dan sayılır. Uydurma sütun
/// əlavə etmək əvəzinə jurnaldan oxuyuruq: mənbə TƏKDİR və gecə yarısı sıfırlanması
/// avtomatikdir (tarix filtri), heç bir planlayıcı tələb etmir.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseFaceState : TenantScopedRepositoryBase, IFaceState
{
    private readonly IConfigManager _config;
    private readonly SupabaseFaceEnrollmentStore _enrollment;
    private readonly ILogger<SupabaseFaceState> _log;

    public SupabaseFaceState(
        IConfigManager config, SupabaseFaceEnrollmentStore enrollment, ILogger<SupabaseFaceState> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _enrollment = enrollment ?? throw new ArgumentNullException(nameof(enrollment));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(string operation, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        return src ?? throw new InvalidOperationException(
            $"Postgres bağlantısı konfiqurasiya olunmayıb — {operation} əməliyyatı yerinə yetirilmədi.");
    }

    // ── köhnə (scope-suz) yol: Root ilə işləyir, port səviyyəsində bax IFaceState şərhi ──

    public Task<FaceStateSnapshot> GetAsync(Guid employeeId, CancellationToken ct = default)
        => GetAsync(TenantScope.Root, employeeId, ct);

    public Task<float[]?> GetReferenceEmbeddingAsync(Guid employeeId, CancellationToken ct = default)
        => GetReferenceEmbeddingAsync(TenantScope.Root, employeeId, ct);

    public Task OnMatchAsync(Guid employeeId, double similarity, CancellationToken ct = default)
        => OnMatchAsync(TenantScope.Root, employeeId, similarity, ct);

    public Task<int> OnMismatchAsync(Guid employeeId, double similarity, CancellationToken ct = default)
        => OnMismatchAsync(TenantScope.Root, employeeId, similarity, ct);

    // ── scope-lu yol ──

    public async Task<FaceStateSnapshot> GetAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("üz vəziyyətinin oxunması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT e.face_mismatch_attempts,
                   e.face_locked_until,
                   (SELECT COUNT(*)
                      FROM kompasos.face_verification_log l
                     WHERE l.employee_id = e.id
                       AND l.result <> 'SUCCESS'
                       AND l.occurred_at >= date_trunc('day', now()))
              FROM kompasos.employees e
             WHERE e.id = @e
               AND (@t::uuid IS NULL OR e.tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            // Sətir tapılmadı — işçi bu kirayəçidə yoxdur. FAIL-CLOSED: «sıfır uğursuzluq,
            // kilid yoxdur» qaytarmaq naməlum ID ilə üz qapısını açıq saxlayardı.
            throw new InvalidOperationException(
                $"Üz vəziyyəti oxuna bilmədi: {employeeId} işçisi bu kirayəçidə tapılmadı.");
        }

        return new FaceStateSnapshot(
            ConsecutiveMismatches: r.IsDBNull(0) ? 0 : r.GetInt16(0),
            DailyFailCount: (int)r.GetInt64(2),
            LockedUntilUtc: r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1).ToUniversalTime());
    }

    public Task<float[]?> GetReferenceEmbeddingAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
        // Deşifrə və oxu TƏK yerdə — qeydiyyat saxlayıcısında. İkinci nüsxə yazsaydıq,
        // seriallaşdırma formatı dəyişəndə biri sükutla köhnə qalardı.
        => _enrollment.GetEmbeddingAsync(scope, employeeId, ct);

    public async Task OnMatchAsync(
        TenantScope scope, Guid employeeId, double similarity, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("uğurlu üz doğrulamasının yazılması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.employees
               SET face_mismatch_attempts = 0,
                   face_locked_until      = NULL,
                   updated_at             = now()
             WHERE id = @e
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> OnMismatchAsync(
        TenantScope scope, Guid employeeId, double similarity, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await RequireSourceAsync("üz uyğunsuzluğunun yazılması", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // ATOMİK artım + yeni dəyərin oxunması. Ayrı SELECT/UPDATE olsaydı iki paralel
        // cəhd eyni dəyəri oxuyub eyni dəyəri yazar, yəni iki uğursuzluq BİR sayılardı.
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.employees
               SET face_mismatch_attempts = face_mismatch_attempts + 1,
                   updated_at             = now()
             WHERE id = @e
               AND (@t::uuid IS NULL OR tenant_id = @t)
            RETURNING face_mismatch_attempts", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);

        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is null)
        {
            _log.LogError(
                "FACE_MISMATCH_NOT_RECORDED employee={Emp} — sətir tapılmadı, sayğac ARTMADI. " +
                "Kilid həddi bu işçi üçün heç vaxt çatmayacaq.", employeeId);
            throw new InvalidOperationException(
                $"Üz uyğunsuzluğu yazılmadı: {employeeId} işçisi bu kirayəçidə tapılmadı.");
        }

        return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;
}
