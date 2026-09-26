using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `SessionManagementUseCase` (authentication.py) C# portu — SEC-011.
///
/// **Model:** raw token yalnız istifadəçiyə/klientə qaytarılır; store-da yalnız SHA-256
/// hash saxlanır (token DB oğurluğu halında da istifadəçi sessiyasına giriş olmasın).
/// Absolute və idle timeout AYRICA — hər Touch idle-i sıfırlayır amma absolute-i toxumur.
/// </summary>
public interface ISessionManager
{
    /// <summary>Yeni sessiya yaradır; raw token və handle qaytarır.</summary>
    Task<IssuedSession> IssueAsync(
        Guid tenantId,
        Guid employeeId,
        SessionProfile profile,
        string? ipAddress = null,
        string? deviceUuid = null,
        CancellationToken cancellationToken = default);

    /// <summary>Token yoxlayır; expired/revoked halda null.</summary>
    Task<SessionSnapshot?> ValidateAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sessiyanın vəziyyəti — <see cref="ValidateAsync"/>-dən FƏRQİ: «qəti bitib» ilə
    /// «yoxlaya bilmədim» AYRILIR.
    ///
    /// <para>
    /// <b>Niyə lazım oldu (2026-09-26):</b> «Açıq sessiyalar» ekranından dayandırılan sessiya
    /// bitmirdi. Baza sətri ləğv edirdi (jurnal: <c>SESSION_EXPIRED … revoked=true</c>), lakin
    /// klient <see cref="ValidateAsync"/>-in <c>null</c>-unu şəbəkə xətası ilə EYNİ sayırdı və
    /// ardıcıl 3 uğursuz yoxlama (≈3–4 dəqiqə) gözləyirdi — istifadəçi bu müddətdə içəridə
    /// qalırdı. 3-cəhd qaydası şəbəkə qırılması üçündür; bazanın «ləğv olunub» cavabı isə
    /// qəti faktdır və gözləmə tələb etmir.
    /// </para>
    ///
    /// <para>
    /// Defolt implementasiya fərqi BİLMİR (<c>null</c> → <see cref="SessionCheck.Unknown"/>),
    /// yəni köhnə davranışı saxlayır; qəti cavabı verə bilən anbar onu əvəz edir.
    /// </para>
    /// </summary>
    async Task<SessionCheck> CheckAsync(string token, CancellationToken cancellationToken = default)
        => await ValidateAsync(token, cancellationToken).ConfigureAwait(false) is null
            ? SessionCheck.Unknown
            : SessionCheck.Valid;

    /// <summary>Idle timeout-u sıfırlayır (activity ping). Session tapılmasa səssiz keçir.</summary>
    Task TouchAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>Sessiyanı bağlayır (logout, admin revoke). Idempotent.</summary>
    Task RevokeAsync(string token, string? reason = null, CancellationToken cancellationToken = default);
}

/// <summary>Yeni yaradılan sessiya — <see cref="Token"/> yalnız burada qaytarılır (store-da hash var).</summary>
public sealed record IssuedSession(
    string Token,
    Guid SessionId,
    Guid EmployeeId,
    Guid TenantId,
    SessionProfile Profile,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset AbsoluteExpiryUtc,
    TimeSpan IdleTimeout);

/// <summary>Sessiya yoxlamasının nəticəsi — bax <see cref="ISessionManager.CheckAsync"/>.</summary>
public enum SessionCheck
{
    /// <summary>Sessiya etibarlıdır.</summary>
    Valid = 0,

    /// <summary>
    /// Yoxlamaq mümkün olmadı (kirayəçi konteksti yoxdur, server saatı təsdiqlənməyib, sətir
    /// oxunmadı). Tək belə cavab çıxış üçün səbəb DEYİL — ardıcıl cəhd sayılır.
    /// </summary>
    Unknown = 1,

    /// <summary>Sətir ləğv olunub (istifadəçinin öz çıxışı və ya «Sessiyanı dayandır»). Qəti.</summary>
    Revoked = 2,

    /// <summary>Server tərəfində müddəti bitib (hərəkətsizlik və ya mütləq tavan). Qəti.</summary>
    Expired = 3,
}

/// <summary>Validasiya nəticəsi — active sessiyanın metadata-sı.</summary>
public sealed record SessionSnapshot(
    Guid SessionId,
    Guid EmployeeId,
    Guid TenantId,
    SessionProfile Profile,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset LastActivityUtc,
    DateTimeOffset AbsoluteExpiryUtc);
