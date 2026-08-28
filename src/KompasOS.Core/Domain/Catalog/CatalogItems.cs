using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.Catalog;

/// <summary>
/// SPEC bölmə 4 — üç kataloq: İş Rejimləri, Cərimə Növləri, İcazə Növləri
/// (Python <c>catalog_management.py</c> köçürməsi).
/// <para>
/// <b>NİYƏ <c>Delete()</c> METODU YOXDUR:</b> yalnız <see cref="Deactivate"/>.
/// Fiziki silmə keçmiş cərimənin/icazənin səbəbini «naməlum»a çevirərdi — audit
/// izini əbədi qırardı.
/// </para>
/// </summary>
public sealed class WorkMode : AggregateRoot
{
    public WorkMode(Guid id, Guid tenantId, string name, string scheduleLabel, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        Id = id; TenantId = tenantId; Name = name.Trim(); ScheduleLabel = scheduleLabel; IsActive = isActive;
    }
    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; private set; }
    public string ScheduleLabel { get; private set; }
    public bool IsActive { get; private set; }
    public void Rename(string name, string scheduleLabel)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        Name = name.Trim(); ScheduleLabel = scheduleLabel; IsActive = true;
    }
    public void Deactivate() => IsActive = false;
}

/// <summary>Cərimə növü — məbləği kataloqdan gəlir (Kamera Operatoru sərbəst məbləğ təyin edə bilməz).</summary>
public sealed class FineTypeCatalogItem : AggregateRoot
{
    public FineTypeCatalogItem(Guid id, Guid tenantId, string name, Money standardAmount, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        if (standardAmount.IsNegative) throw new ArgumentException("Standart məbləğ mənfi ola bilməz.", nameof(standardAmount));
        Id = id; TenantId = tenantId; Name = name.Trim(); StandardAmount = standardAmount; IsActive = isActive;
    }
    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; private set; }
    public Money StandardAmount { get; private set; }
    public bool IsActive { get; private set; }
    public void Update(string name, Money amount)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        if (amount.IsNegative) throw new ArgumentException("Məbləğ mənfi ola bilməz.", nameof(amount));
        Name = name.Trim(); StandardAmount = amount; IsActive = true;
    }
    public void Deactivate() => IsActive = false;

    /// <summary>YENİ cərimə üçün məbləğ — deaktiv növ istisna atır (anti-fraud).</summary>
    public Money AmountForNewFine()
    {
        if (!IsActive) throw new InvalidOperationException($"«{Name}» kataloq sətri deaktivdir; yeni cərimədə seçilə bilməz.");
        return StandardAmount;
    }
}

/// <summary>İcazə növü — «Nahar Fasiləsi» kimi kateqoriyalar. HR idarə edir.</summary>
public sealed class LeaveTypeCatalogItem : AggregateRoot
{
    public LeaveTypeCatalogItem(Guid id, Guid tenantId, string name, int defaultDurationMinutes, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        if (defaultDurationMinutes < 0) throw new ArgumentException("Müddət mənfi ola bilməz.", nameof(defaultDurationMinutes));
        Id = id; TenantId = tenantId; Name = name.Trim();
        DefaultDurationMinutes = defaultDurationMinutes; IsActive = isActive;
    }
    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; private set; }
    public int DefaultDurationMinutes { get; private set; }
    public bool IsActive { get; private set; }
    public void Update(string name, int defaultDurationMinutes)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Ad boş ola bilməz.", nameof(name));
        if (defaultDurationMinutes < 0) throw new ArgumentException("Müddət mənfi ola bilməz.", nameof(defaultDurationMinutes));
        Name = name.Trim(); DefaultDurationMinutes = defaultDurationMinutes; IsActive = true;
    }
    public void Deactivate() => IsActive = false;
}
