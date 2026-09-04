using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `AdminLoginUseCase.login(username, password)` ekvivalenti (authentication.py:282).
/// Səhər gündəlik ilk giriş — hər işçi öz account-u ilə (username + parol) daxil olur.
/// PIN yalnız gün boyu fasilə/qayıdış üçün (Break dialog-unda) istifadə olunur.
/// </summary>
public interface IPasswordAuthenticator
{
    /// <summary>
    /// username + parol yoxlanışı. Argon2id + pepper (SPEC SEC-005).
    /// Mövcud olmayan hesab halında da Argon2 hesablaması aparılır — timing oracle qorunması.
    /// </summary>
    Task<PasswordLoginResult> LoginAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// İstifadəçinin ÖZ şifrəsini dəyişməsi (Python <c>CredentialWriter.set_password</c>
    /// + <c>LoginStage.MUST_CHANGE_PASSWORD</c> axınının qapanışı).
    /// <para>
    /// Axın: cari şifrə yoxlanılır → yeni şifrə <see cref="Domain.Auth.PasswordPolicy"/>-yə
    /// görə validasiya edilir → Argon2id + pepper ilə hash-lənir →
    /// <c>password_hash</c> yazılır və <c>must_change_password</c> təmizlənir.
    /// </para>
    /// <para>
    /// <b>Niyə lazımdır:</b> bu metod olmadan <see cref="PasswordLoginOutcome.MustChangePassword"/>
    /// qaytarılan hesab HEÇ VAXT giriş edə bilmirdi — admin şifrəni sıfırladıqdan sonra
    /// istifadəçi kilidli qalırdı.
    /// </para>
    /// </summary>
    Task<PasswordChangeResult> ChangeOwnPasswordAsync(
        string username,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);
}

public enum PasswordChangeOutcome
{
    Success = 0,
    /// <summary>Cari şifrə yanlışdır (və ya hesab tapılmadı).</summary>
    InvalidCurrentPassword = 1,
    /// <summary>Yeni şifrə siyasətə uyğun deyil — <see cref="PasswordChangeResult.PolicyProblems"/>-ə bax.</summary>
    WeakPassword = 2,
    /// <summary>Yeni şifrə köhnə ilə eynidir.</summary>
    SameAsCurrent = 3,
    /// <summary>Hesab deaktivdir.</summary>
    Deactivated = 4,
    /// <summary>Hesab müvəqqəti bloklanıb (brute-force throttle).</summary>
    LockedOut = 5,
    Error = 99,
}

public sealed record PasswordChangeResult(
    PasswordChangeOutcome Outcome,
    string? DiagnosticMessage = null,
    System.Collections.Generic.IReadOnlyList<string>? PolicyProblems = null);

public enum PasswordLoginOutcome
{
    Success = 0,
    InvalidCredentials = 1,
    LockedOut = 2,
    Deactivated = 3,
    MustChangePassword = 4,
    /// <summary>DB əlçatmazdır və ya sxem uyğunsuzdur — istifadəçi log-a baxsın.</summary>
    Error = 99,
}

public sealed record PasswordLoginResult(
    PasswordLoginOutcome Outcome,
    Guid? EmployeeId = null,
    Guid? TenantId = null,
    Guid? StoreId = null,
    SystemRole Role = SystemRole.Seller,
    string? FullName = null,
    string? Username = null,
    string? DiagnosticMessage = null);
