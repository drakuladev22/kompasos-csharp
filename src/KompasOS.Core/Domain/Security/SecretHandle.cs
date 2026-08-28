using System;

namespace KompasOS.Core.Domain.Security;

/// <summary>
/// SPEC SEC-016 — Sirri (bot token, ERP parolu, webhook imza açarı) DOMENDƏ SAXLAMA reyestri.
/// <para>
/// Aqreqat sirrin plain-text formasını daşımır — YALNIZ referens (id + maska + son yenilənmə).
/// Real şifrəli dəyər Infrastructure-dədır (<c>secret_encrypted</c> sütunu, AES-256-GCM).
/// </para>
/// <para>
/// <b>Niyə ayrı value object:</b> `string bot_token` sahəsi domendə olsaydı, audit-ə düşən
/// snapshot da onu daşıyardı — halbuki audit-lər export oluna bilir. Handle isə maskalanmış
/// formanı VƏ dəyişildiyi faktı auditə verir, gizli mətni yox.
/// </para>
/// </summary>
public sealed record SecretHandle(string Mask, DateTimeOffset UpdatedAtUtc)
{
    /// <summary>Sirr hələ təyin edilməyib — kart ekranı «qurulmayıb» kimi göstərir.</summary>
    public static SecretHandle None { get; } = new(string.Empty, DateTimeOffset.MinValue);

    public bool IsConfigured => Mask.Length > 0;
}
