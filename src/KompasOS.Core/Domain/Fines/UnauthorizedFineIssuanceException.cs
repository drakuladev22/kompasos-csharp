using System;

namespace KompasOS.Core.Domain.Fines;

/// <summary>
/// FAZA 6 / Y-31 — `can_issue_fines` effektiv icazəsi olmadan manual cərimə yazma cəhdi.
/// <para>
/// <b>Niyə ayrıca tip (<see cref="UnauthorizedAccessException"/> deyil):</b> UI qatı bu halı
/// «şəbəkə xətası» və ya «doğrulama xətası»ndan AYIRD etməlidir — istifadəçiyə göstərilən
/// mesaj fərqlidir və hadisə anti-fraud siqnalı kimi audit olunur. Ümumi çərçivə istisnasını
/// tutmaq isə təsadüfən başqa mənbədən gələn icazə xətasını da udardı.
/// </para>
/// <para>
/// <b>Niyə <see cref="StoreScopeViolationException"/>-dan ayrıdır:</b> o, «düzgün icazəli
/// aktor SƏHV mağazada» halıdır; bu isə «icazəsi ÜMUMİYYƏTLƏ olmayan aktor». İkisi ayrı
/// audit action-larına yazılır və ayrı-ayrı araşdırılır.
/// </para>
/// </summary>
public sealed class UnauthorizedFineIssuanceException : Exception
{
    public UnauthorizedFineIssuanceException(string message) : base(message) { }

    public UnauthorizedFineIssuanceException(string message, Exception innerException)
        : base(message, innerException) { }
}
