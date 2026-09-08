using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <c>auth_sessions</c> cədvəli üçün port (SPEC SEC-011).
/// Python <c>domain/interfaces/ports.AuthSessionRepository</c>-nin ekvivalenti.
/// </summary>
public interface IAuthSessionStore
{
    /// <summary>Token hash-ə görə sessiya tapır (tenant scope daxilində). Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AuthSession?> GetByTokenHashAsync(Guid tenantId, string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı id-yə görə tapır. Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AuthSession?> GetByIdAsync(Guid tenantId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı upsert edir (issue, touch, revoke — hamısı bu yolla).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default);

    /// <summary>
    /// #61 — açıq sessiyaların siyahısı (idarəetmə ekranı üçün).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> portda YALNIZ tək sətir oxuyan metodlar vardı (token hash-ə və
    /// id-yə görə). Yəni «kim harada açıq qalıb?» sualına cavab verən heç bir yol yox idi və
    /// <c>can_revoke_sessions</c> bayrağı praktikada heç nə etmirdi.
    /// </para>
    ///
    /// <para>
    /// <b>Süzgəc SQL-dədir, kodda yox:</b> ləğv olunmuş və müddəti keçmiş sətirlər bazada
    /// qalır (audit). Hamısını çəkib kodda süzsəydik, illər sonra ekran minlərlə ölü sətri
    /// şəbəkədən keçirərdi.
    /// </para>
    ///
    /// <para>
    /// Defolt implementasiya AÇIQ istisna atır — boş siyahı «heç kim daxil olmayıb» kimi
    /// oxunardı və bu, təhlükəsizlik ekranında yalan olardı.
    /// </para>
    /// </summary>
    /// <param name="nowUtc">Müddət yoxlaması üçün SERVER vaxtı — <c>now()</c> DEYİL (TIME-1).</param>
    Task<IReadOnlyList<AuthSession>> ListActiveAsync(
        Guid tenantId, DateTimeOffset nowUtc, int limit = 200, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu anbar sessiya siyahısını dəstəkləmir — `IAuthSessionStore.ListActiveAsync` " +
            "implementasiya olunmayıb.");
}
