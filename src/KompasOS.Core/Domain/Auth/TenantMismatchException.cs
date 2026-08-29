using System;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Cross-tenant leakage cəhdi aşkarlandıqda atılan struktur zəmanət istisnası (SEC-008).
/// <para>
/// <b>Niyə ayrı istisna:</b> tenant mismatch adi doğrulama xətası deyil — SPEC bölmə 5/7/8
/// RLS-nin ikinci qatı kimi kod tərəfi assertion tələb edir. Ümumi
/// <see cref="InvalidOperationException"/> ilə birləşdirsək, security-critical audit-i
/// digər log-lardan ayırmaq mümkün olmayacaq. <see cref="IsSecurityCritical"/> flag-ı
/// üst qatlara (audit writer, telemetry) həmişə yüksək prioritetlə çatdırılmalı olduğunu bildirir.
/// </para>
/// <para>
/// <b>Niyə tenant ID-ləri maskalanır:</b> istisna mesajı log-a, exception page-ə və
/// ehtimalla client-ə də düşə bilər. Tam GUID başqa tenant-ın mövcudluğunu təsdiq edərdi
/// (existence disclosure). Son 4 hex kifayət qədər debug siqnalıdır, amma full-id sızmır.
/// </para>
/// </summary>
public sealed class TenantMismatchException : Exception
{
    /// <summary>Beklənən tenant scope (aktorun kontekstindən).</summary>
    public Guid ExpectedTenantId { get; }

    /// <summary>Faktiki tenant (yazılmış sətir və ya sorğu parametri).</summary>
    public Guid ActualTenantId { get; }

    /// <summary>Hansı əməliyyat zamanı aşkarlanıb (audit üçün).</summary>
    public string Operation { get; }

    /// <summary>
    /// Struktur zəmanət istisnalarını adi biznes xətalarından ayıran flag.
    /// Audit sink və telemetry pipeline-ı bu flag-a görə yönləndirmə edir.
    /// </summary>
    public bool IsSecurityCritical => true;

    public TenantMismatchException(Guid expectedTenantId, Guid actualTenantId, string operation)
        : base(BuildMessage(expectedTenantId, actualTenantId, operation))
    {
        ExpectedTenantId = expectedTenantId;
        ActualTenantId = actualTenantId;
        Operation = operation ?? throw new ArgumentNullException(nameof(operation));
    }

    private static string BuildMessage(Guid expected, Guid actual, string operation)
    {
        // Son 4 hex: bax XML-doc — existence disclosure-a qarşı maska.
        return $"Tenant scope mismatch during '{operation}': expected …{Mask(expected)}, actual …{Mask(actual)}.";
    }

    private static string Mask(Guid id)
    {
        var hex = id.ToString("N");
        return hex.Substring(hex.Length - 4);
    }
}
