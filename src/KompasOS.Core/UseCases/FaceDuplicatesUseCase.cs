using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;

namespace KompasOS.Core.UseCases;

/// <summary>
/// v2backlog Faza 6.2 — Duplicate-Employee aşkarlaması (Exception Engine-ə bağlı).
/// <para>
/// <b>Hədd niyə yeni Root açarı deyil:</b> «bu iki vektor eyni adamdırmı?» sualının həddi
/// artıq sistemdədir — <c>FACE_MATCH_TOLERANCE</c>. Doğrulama axını məhz bu həddin
/// içində olan məsafəni «eyni adam» kimi qəbul edir. Dublikat aşkarlaması EYNİ standartdan
/// istifadə etməsəydi, doğrulama «eynidir» deyən cütlük dublikat siyahısına düşməzdi
/// (və ya əksinə) — Root toleransı dəyişəndə hər iki sualın cavabı BİRLİKDƏ dəyişməlidir.
/// </para>
/// <para>
/// <b>Silmir:</b> araşdırma qərarı HR-dədir; qeydiyyatlar avtomatik ləğv edilmir.
/// </para>
/// </summary>
public sealed class FaceDuplicatesUseCase
{
    private const int DisplayPrecision = 4;

    private readonly IFaceProfileReader _profiles;

    public FaceDuplicatesUseCase(IFaceProfileReader profiles)
    {
        _profiles = profiles;
    }

    /// <summary>
    /// Tenant-daxili bütün qeydiyyatlı işçilər arasında toleransdan yaxın cütləri qaytarır.
    /// </summary>
    public async Task<IReadOnlyList<FaceDuplicateFinding>> FindAsync(
        Guid tenantId, double tolerance, DateTimeOffset asOf, CancellationToken ct = default)
    {
        var raw = await _profiles.ListAllProfilesAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
        var profiles = new List<FaceProfileSnapshot>();
        foreach (var p in raw)
            if (p.Embedding is { Length: > 0 })
                profiles.Add(p);
        profiles.Sort((a, b) => a.EmployeeId.CompareTo(b.EmployeeId));

        var today = asOf.UtcDateTime.Date.ToString("yyyy-MM-dd");
        var findings = new List<FaceDuplicateFinding>();

        // HƏR CÜTLÜYÜ BİR DƏFƏ, kiçik-ID əvvəl.
        for (var i = 0; i < profiles.Count; i++)
        {
            for (var j = i + 1; j < profiles.Count; j++)
            {
                var left = profiles[i];
                var right = profiles[j];
                // Fərqli ölçü = kitabxana versiyası dəyişib; cüt müqayisəsiz — yalan pozitiv olardı.
                if (left.Embedding.Length != right.Embedding.Length) continue;
                var distance = EuclideanDistance(left.Embedding, right.Embedding);
                if (distance >= tolerance) continue;
                var store = left.StoreId ?? right.StoreId;
                var pairKey = $"{left.EmployeeId}:{right.EmployeeId}";
                findings.Add(new FaceDuplicateFinding(
                    LeftEmployeeId: left.EmployeeId,
                    RightEmployeeId: right.EmployeeId,
                    StoreId: store,
                    Distance: Math.Round(distance, DisplayPrecision),
                    Tolerance: Math.Round(tolerance, DisplayPrecision),
                    DedupeKey: $"{pairKey}:{today}",
                    DetailAz:
                        "İki fərqli qeydiyyatın üz vektorları sistemin «eyni adam» " +
                        $"toleransından yaxındır (məsafə {Math.Round(distance, DisplayPrecision)} " +
                        $"< hədd {Math.Round(tolerance, DisplayPrecision)}). Araşdırma " +
                        "qərarı HR-dadır — qeydiyyatlar avtomatik silinmir."));
            }
        }
        return findings;
    }

    private static double EuclideanDistance(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var d = (double)a[i] - b[i];
            sum += d * d;
        }
        return Math.Sqrt(sum);
    }
}

/// <summary>
/// Qeydiyyat oxu portu. Struktural olaraq geniş FaceEmbeddingRepository-nin
/// yalnız bu qaydanın gördüyü üzü — testlərdə tək metodlu saxta kifayət edir.
/// </summary>
public interface IFaceProfileReader
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(
        Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu üz profili siyahısı — bağlantı GUC + WHERE NULL-OR-match.</summary>
    Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(
        TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListAllProfilesAsync(tid, cancellationToken);
#pragma warning restore CS0618
    }
}
