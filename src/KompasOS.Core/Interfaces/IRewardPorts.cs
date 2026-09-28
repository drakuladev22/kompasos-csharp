using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;

namespace KompasOS.Core.Interfaces;

/// <summary>Hədiyyə kataloqu (<c>kompasos.rewards</c>).</summary>
public interface IRewardCatalogRepository
{
    Task<IReadOnlyList<Reward>> ListAsync(TenantScope scope, bool includeInactive, CancellationToken ct = default);
    Task<Reward?> GetAsync(TenantScope scope, Guid rewardId, CancellationToken ct = default);

    /// <summary>Yeni sətir yaradır və ya mövcudu yeniləyir (id üzrə).</summary>
    Task SaveAsync(TenantScope scope, Reward reward, CancellationToken ct = default);
}

public enum RedemptionInsertOutcome
{
    Inserted,

    /// <summary>İstənən anda balans çatmır (başqa sorğu eyni xalı artıq bloklayıb ola bilər).</summary>
    InsufficientPoints,

    /// <summary>Stok bitib və ya hədiyyə passivləşdirilib.</summary>
    Unavailable,
}

/// <summary>Hədiyyə sorğuları (<c>kompasos.reward_redemptions</c>).</summary>
public interface IRewardRedemptionRepository
{
    /// <summary>
    /// ATOMİK sorğu: balans ≥ qiymət VƏ stok varsa sətri yazır və stoku bir azaldır — hamısı bir
    /// tranzaksiyada, işçi üzrə kilid altında. Ayrı «balansı oxu → yaz» iki paralel kliklə eyni xalı
    /// iki hədiyyəyə xərcləməyə imkan verərdi.
    /// </summary>
    Task<RedemptionInsertOutcome> TryInsertAsync(TenantScope scope, RewardRedemption redemption, CancellationToken ct = default);

    /// <summary>
    /// Tək sorğu — işçinin adı və filialı ilə birlikdə: qərar verən mağaza səviyyəli icraçının
    /// filial sərhədi ekranın göndərdiyi rəqəmlə deyil, bazadakı faktla yoxlanır.
    /// </summary>
    Task<RedemptionQueueRow?> GetAsync(TenantScope scope, Guid redemptionId, CancellationToken ct = default);

    /// <summary>İşçinin öz sorğuları — ən yenisi əvvəl.</summary>
    Task<IReadOnlyList<RewardRedemption>> ListForEmployeeAsync(TenantScope scope, Guid employeeId, int limit, CancellationToken ct = default);

    /// <summary>Açıq sorğular (gözləyən + təsdiqlənmiş) — hədiyyə ilə məşğul olanın növbəsi.</summary>
    Task<IReadOnlyList<RedemptionQueueRow>> ListOpenAsync(TenantScope scope, int limit, CancellationToken ct = default);

    /// <summary>
    /// ŞƏRTİ keçid: sətir hələ <paramref name="expectedPrevious"/> vəziyyətindədirsə yenilənir.
    /// Rədd halında stok da eyni tranzaksiyada geri qaytarılır. <c>false</c> — başqası qabaqladı.
    /// </summary>
    Task<bool> TryMarkDecidedAsync(TenantScope scope, RewardRedemption redemption, RedemptionStatus expectedPrevious,
        CancellationToken ct = default);

    /// <summary>İşçinin indi xərcləyə biləcəyi xal: qazanılan − bloklanan (heç vaxt mənfi deyil).</summary>
    Task<int> AvailablePointsAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default);
}

/// <summary>Növbə sətri — sorğu + işçinin adı və filialı (ekran ayrıca oxumasın).</summary>
/// <param name="StoreId">İşçinin əsas filialı — mağaza səviyyəli icraçı yalnız öz filialını görür.</param>
public sealed record RedemptionQueueRow(RewardRedemption Redemption, string EmployeeName, Guid? StoreId, string? StoreName);

/// <summary>Aylıq satış xalı mənbəyi — 1C satışları (<c>sales_transactions</c>) + verilmiş xallar.</summary>
public interface IMonthlySalesPointsSource
{
    Task<MonthlySalesSnapshot> ListAsync(TenantScope scope, DateOnly monthStart, CancellationToken ct = default);

    /// <summary>
    /// Ay üçün xal yazır — YALNIZ həmin ay üçün artıq verilmiş cəm hələ də
    /// <paramref name="expectedAlreadyAwarded"/>-dirsə (başqa təsdiqləyən eyni anda yazmayıbsa).
    /// </summary>
    Task<bool> TryAwardAsync(TenantScope scope, Guid employeeId, DateOnly monthStart, int points,
        int expectedAlreadyAwarded, string reason, CancellationToken ct = default);
}

/// <param name="EmployeeId">İşçi.</param>
/// <param name="StoreId">İşçinin əsas filialı — mağaza səviyyəli təsdiqləyən yalnız öz filialını görür.</param>
/// <param name="SalesTotal">Ayın satış cəmi — işçiyə bağlanmış VƏ baxış növbəsində olmayan 1C sənədləri.</param>
/// <param name="AlreadyAwarded">Bu ay üçün artıq verilmiş xal (əvvəlki təsdiqlər).</param>
public sealed record MonthlySalesRow(
    Guid EmployeeId, string EmployeeName, Guid? StoreId, string? StoreName,
    decimal SalesTotal, int Transactions, int AlreadyAwarded);

/// <param name="ReviewQueueCount">
/// «Şübhəli satışlar» növbəsindəki (işçiyə bağlanmamış və ya aşağı əminlikli, hələ təsdiqlənməmiş)
/// sənəd sayı — XAL VERMİR. Növbədə təsdiqlənən kimi işçinin cəminə düşür və növbəti təsdiq
/// onu delta ilə yazır.
/// </param>
public sealed record MonthlySalesSnapshot(IReadOnlyList<MonthlySalesRow> Rows, int ReviewQueueCount, decimal ReviewQueueTotal);
