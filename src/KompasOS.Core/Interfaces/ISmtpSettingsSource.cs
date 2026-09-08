using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// #31 — SMTP quraşdırmasının oxu/yazı portu.
///
/// <para>
/// <b>Parol AYRI metodla verilir və heç vaxt geri OXUNMUR</b> (<see cref="SaveAsync"/> onu
/// alır, <see cref="GetAsync"/> isə yalnız «quraşdırılıb» bayrağını qaytarır). Bu, sirrin
/// ekrana və diaqnostikaya çıxma yolunu STRUKTUR olaraq bağlayır — «yadda saxla, sonra
/// göstərmə» qaydası koda deyil, imzaya yazılıb.
/// </para>
/// </summary>
public interface ISmtpSettingsSource
{
    /// <summary>Tenant üçün quraşdırma; sətir yoxdursa <c>null</c>.</summary>
    Task<SmtpSettings?> GetAsync(TenantScope tenantScope, CancellationToken ct = default);

    /// <summary>
    /// Quraşdırmanı yazır.
    /// <param name="newPassword">
    /// <c>null</c> = parol TOXUNULMUR (operator yalnız host/port dəyişir).
    /// Boş sətir = parol SİLİNİR (autentifikasiyasız relay).
    /// </param>
    /// </summary>
    Task SaveAsync(
        TenantScope tenantScope, SmtpSettings settings, string? newPassword,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
        => throw new NotSupportedException(
            "Bu SMTP adapteri yazmağı dəstəkləmir (yalnız-oxu).");
}
