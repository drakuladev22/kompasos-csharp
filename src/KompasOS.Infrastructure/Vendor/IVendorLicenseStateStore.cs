using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// Y-39 — vendor lisenziya yoxlamasının OFFLINE vəziyyəti. Bu port olmadan «vendor
/// əlçatmazdır» halının BİTMƏ HƏDDİ yoxdur (bax <see cref="EncryptedLicenseStateStore"/>).
///
/// <para>
/// <b>Niyə Infrastructure-da, Core-da deyil:</b> bu, biznes qaydası deyil — şəbəkə
/// klientinin öz davamlılıq (persistence) detalıdır. Core tərəfdəki lisenziya statusu
/// <c>LicenseStatusUseCase</c>-dədir və <c>license_tenants</c> sətrindən hesablanır;
/// burada saxlanan yeganə şey «vendor API-yə son uğurlu çağırış nə vaxt oldu» faktıdır.
/// </para>
/// </summary>
public interface IVendorLicenseStateStore
{
    Task<VendorLicenseOfflineState> ReadAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Uğurlu çağırış — offline lövbəri SIFIRLANIR.</summary>
    Task<VendorLicenseOfflineState> RecordSuccessAsync(Guid tenantId, DateTimeOffset atUtc, CancellationToken ct = default);

    /// <summary>Əlçatmaz çağırış — lövbər qoyulur (varsa TOXUNULMUR) və sayğac artır.</summary>
    Task<VendorLicenseOfflineState> RecordUnreachableAsync(Guid tenantId, DateTimeOffset atUtc, CancellationToken ct = default);
}

/// <summary>
/// <paramref name="FirstUnreachableUtc"/> — fasiləsiz əlçatmazlıq seriyasının BAŞLANĞICI.
/// Grace pəncərəsi məhz bu andan ölçülür; ilk uğurlu cavabda <c>null</c> olur.
/// </summary>
public sealed record VendorLicenseOfflineState(
    DateTimeOffset? LastSuccessUtc,
    DateTimeOffset? FirstUnreachableUtc,
    int ConsecutiveFailures)
{
    public static VendorLicenseOfflineState Empty => new(null, null, 0);

    /// <summary>
    /// Lövbərdən keçən müddət. Saat geri çəkilibsə mənfi çıxa bilər — <c>TimeSpan.Zero</c>-a
    /// sıxılır ki, «mənfi müddət» hesablamanı sükutla Grace-ə çevirməsin.
    /// </summary>
    public TimeSpan OfflineFor(DateTimeOffset nowUtc) =>
        FirstUnreachableUtc is { } anchor && nowUtc > anchor ? nowUtc - anchor : TimeSpan.Zero;
}
