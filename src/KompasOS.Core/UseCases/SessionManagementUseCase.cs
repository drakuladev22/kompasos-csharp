using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SESSİYA İDARƏSİ — açıq sessiyaların siyahısı və uzaqdan ləğvi (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>can_revoke_sessions</c> bayrağı kataloqda vardı və seed-də
/// paylanırdı, LAKİN bütün kod bazasında bir dəfə də yoxlanmırdı. Sessiya aqreqatında
/// <see cref="AuthSession.Revoke"/> metodu vardı, anbar da <c>SaveAsync</c> ilə onu yaza
/// bilirdi — sadəcə heç kim çağırmırdı. Yəni oğurlanmış noutbukdakı açıq sessiyanı
/// dayandırmağın YEGANƏ yolu bazaya əl ilə <c>UPDATE</c> yazmaq idi.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca use-case, <see cref="UserManagementUseCase"/>-in içində deyil:</b> orası
/// İŞÇİ aqreqatını idarə edir (vəzifə, kredensial, deaktivasiya); sessiya isə ayrı aqreqatdır
/// və ayrı bayraq daşıyır. Birləşdirsəydik, PIN sıfırlama icazəsi olan hər kəs sessiya
/// ləğvinə də çıxış qazanardı.
/// </para>
///
/// <para>
/// <b>Ləğv SİLMƏ DEYİL:</b> sətir qalır, yalnız <c>revoked_at</c>/<c>revoked_by</c>/səbəb
/// doldurulur — «kim kimin sessiyasını nə vaxt və niyə dayandırdı» sualı audit-kritikdir.
/// </para>
/// </summary>
public sealed class SessionManagementUseCase
{
    /// <summary>
    /// Ləğv səbəbinin minimum uzunluğu — <b>Root parametri DEYİL</b>: human-erqonomikası.
    /// Boş səbəb sonrakı araşdırmanı mənasız edərdi («niyə çıxarıldım?» sualı cavabsız qalar).
    /// </summary>
    public const int MinRevokeReasonLength = 10;

    private readonly IAuthSessionStore _sessions;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public SessionManagementUseCase(
        IAuthSessionStore sessions,
        IPermissionService permissions,
        IServerClock clock,
        IAuditLog audit)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// Açıq sessiyalar. Səlahiyyət yoxdursa AÇIQ istisna atılır (fail-closed) — boş siyahı
    /// «heç kim daxil olmayıb» kimi oxunardı və bu, təhlükəsizlik ekranında yalan olardı.
    /// </summary>
    public async Task<IReadOnlyList<AuthSession>> ListActiveAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, "session.list", ct).ConfigureAwait(false);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        return await _sessions.ListActiveAsync(scope.TenantId, now, cancellationToken: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sessiyanı dayandırır.
    ///
    /// <para>
    /// <b>Öz sessiyanı ləğv etmək BLOKLANMIR:</b> «bütün cihazlarımdan çıx» qanuni ehtiyacdır.
    /// Self-Escalation Guard burada tətbiq olunmur, çünki bu, səlahiyyət ARTIRMA deyil —
    /// əksinə, öz çıxışını AZALTMAQdır.
    /// </para>
    /// </summary>
    public async Task<bool> RevokeAsync(
        TenantScope scope, Guid actorId, Guid sessionId, string reason, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, "session.revoke", ct).ConfigureAwait(false);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinRevokeReasonLength)
            throw new ArgumentException(
                $"Ləğv səbəbi ən azı {MinRevokeReasonLength} simvol olmalıdır — " +
                "sessiya dayandırılması audit-kritik qərardır.", nameof(reason));

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Ləğv anı sessiyanın etibarlılıq pəncərəsini müəyyən edir — doğrulanmamış saatla
            // yazılsaydı, sessiya «gələcəkdə» ləğv olunmuş görünə bilərdi.
            await _audit.WriteAsync("session.revoke.untrusted_clock", actorId, scope, ct).ConfigureAwait(false);
            throw new InvalidOperationException(
                "Server saatı doğrulanmayıb — sessiya ləğvi yazılmadı.");
        }

        var session = await _sessions.GetByIdAsync(scope.TenantId, sessionId, ct).ConfigureAwait(false);
        if (session is null) return false;

        try { session.Revoke(actorId, cleaned, now); }
        catch (InvalidOperationException)
        {
            // Artıq ləğv edilmiş sessiya — bu, xəta deyil, sadəcə «heç nə dəyişmədi».
            return false;
        }

        await _sessions.SaveAsync(session, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"session.revoked:{sessionId}", actorId, scope, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Fail-closed qapı; rədd edilən cəhd audit-ə yazılır.</summary>
    private async Task RequireAsync(TenantScope scope, Guid actorId, string operation, CancellationToken ct)
    {
        if (await _permissions
            .HasPermissionAsync(scope, actorId, Permission.CanRevokeSessions, ct)
            .ConfigureAwait(false)) return;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "Sessiya idarəsi üçün `can_revoke_sessions` icazəsi tələb olunur.");
    }
}
