using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Python `storage/folder_resolver.py` portu — <c>KompasOS/{Mağaza}/{İl-Ay}/</c> qovluğunu tapır
/// və ya yaradır.
///
/// <para>
/// Tələb: «Cərimə formasında Mağaza seçiləndə şəkil AVTOMATİK olaraq həmin mağazanın Drive
/// qovluğuna düşməlidir — admin heç bir qovluğu əl ilə yaratmamalıdır.»
/// </para>
///
/// <para>
/// <b>Aylıq rotasiya «əməliyyat» deyil, ad sxeminin nəticəsidir:</b> ay dəyişəndə axtarış açarı
/// da dəyişir — keşdə tapılmır, yeni qovluq yaradılır, əvvəlki ayın qovluğuna daha heç nə
/// yazılmır. Ayrıca cron və ya «arxivlə» düyməsi LAZIM DEYİL; ayın 1-də job işləməsə belə sistem
/// düzgün davranır, halbuki vəziyyət saxlayan həll cron uğursuz olanda sükutla səhv qovluğa
/// yazardı.
/// </para>
/// </summary>
public sealed class DriveFolderResolver : IDriveFolderResolver
{
    private readonly IDriveApi _api;
    private readonly IDriveFolderCache _cache;
    private readonly Guid _connectionId;
    private readonly ILogger _log;

    /// <summary>
    /// Eyni prosesdə paralel yükləmələr eyni qovluğu İKİ dəfə yaratmasın deyə (Drive eyniadlı
    /// iki qovluğa icazə verir). <see cref="SemaphoreSlim"/> — <c>lock</c> DEYİL: kilid daxilində
    /// <c>await</c> var və <c>lock</c> bunu ümumiyyətlə qəbul etmir.
    /// </summary>
    private readonly SemaphoreSlim _creationGate = new(1, 1);

    private string? _rootFolderId;

    public DriveFolderResolver(
        IDriveApi api, IDriveFolderCache cache, Guid connectionId, ILogger log, string? rootFolderId = null)
    {
        _api = api;
        _cache = cache;
        _connectionId = connectionId;
        _log = log;
        _rootFolderId = rootFolderId;
    }

    /// <summary>Kök qovluğun ID-si — <c>drive_connections.root_folder_id</c>-yə geri yazmaq üçün.</summary>
    public string? RootFolderId => _rootFolderId;

    public async Task<string> ResolveAsync(
        Guid storeId, string storeName, DateTimeOffset moment, CancellationToken ct = default)
    {
        var period = DriveFolderNaming.YearMonth(moment);

        var cached = await _cache.GetAsync(_connectionId, storeId, period, ct).ConfigureAwait(false);
        if (cached is not null) return cached;

        await _creationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // İkiqat yoxlama: kilidi gözləyərkən başqa tapşırıq yaratmış ola bilər.
            cached = await _cache.GetAsync(_connectionId, storeId, period, ct).ConfigureAwait(false);
            if (cached is not null) return cached;

            var root = await EnsureRootAsync(ct).ConfigureAwait(false);
            var storeFolder = await _api
                .EnsureFolderAsync(DriveFolderNaming.SanitizeFolderName(storeName), root, ct)
                .ConfigureAwait(false);
            var monthFolder = await _api.EnsureFolderAsync(period, storeFolder, ct).ConfigureAwait(false);

            await _cache.PutAsync(_connectionId, storeId, period, monthFolder, ct).ConfigureAwait(false);
            _log.LogInformation(
                "DRIVE_FOLDER_RESOLVED store_id={StoreId} period={Period} folder_id={FolderId}",
                storeId, period, monthFolder);
            return monthFolder;
        }
        finally
        {
            _creationGate.Release();
        }
    }

    /// <summary>Aylıq hesabat üçün <c>KompasOS/Aylıq Cərimə Hesabatları/{İl-Ay}/</c>.</summary>
    public async Task<string> ResolveMonthlyReportFolderAsync(DateTimeOffset moment, CancellationToken ct = default)
    {
        var period = DriveFolderNaming.YearMonth(moment);
        await _creationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var root = await EnsureRootAsync(ct).ConfigureAwait(false);
            var reportsRoot = await _api
                .EnsureFolderAsync(DriveFolderNaming.MonthlyReportFolderName, root, ct)
                .ConfigureAwait(false);
            return await _api.EnsureFolderAsync(period, reportsRoot, ct).ConfigureAwait(false);
        }
        finally
        {
            _creationGate.Release();
        }
    }

    private async Task<string> EnsureRootAsync(CancellationToken ct)
    {
        _rootFolderId ??= await _api
            .EnsureFolderAsync(DriveFolderNaming.RootFolderName, null, ct)
            .ConfigureAwait(false);
        return _rootFolderId;
    }

    /// <summary>
    /// Ayın qovluqlarını əvvəlcədən yaradır — <b>İSTƏYƏ BAĞLI optimallaşdırma</b>. Lazy yaradılma
    /// onsuz da düzgün işləyir; bu, sadəcə ayın ilk cəriməsindəki gecikməni aradan qaldırır.
    /// Bir mağazanın nasazlığı digərlərini DAYANDIRMIR və uğursuzluq heç nəyi pozmur —
    /// növbəti yükləmə qovluğu özü yaradacaq.
    /// </summary>
    public async Task<int> PrewarmAsync(
        IReadOnlyList<(Guid StoreId, string StoreName)> stores, DateTimeOffset moment, CancellationToken ct = default)
    {
        var created = 0;
        foreach (var (storeId, storeName) in stores)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ResolveAsync(storeId, storeName, moment, ct).ConfigureAwait(false);
                created++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "DRIVE_FOLDER_PREWARM_FAILED store_id={StoreId}", storeId);
            }
        }
        return created;
    }
}

/// <summary>Testlər və tək-maşınlı işləmə üçün yaddaş keşi.</summary>
public sealed class InMemoryDriveFolderCache : IDriveFolderCache
{
    private readonly ConcurrentDictionary<(Guid, Guid, string), string> _entries = new();

    public Task<string?> GetAsync(Guid connectionId, Guid storeId, string yearMonth, CancellationToken ct = default) =>
        Task.FromResult(_entries.TryGetValue((connectionId, storeId, yearMonth), out var id) ? id : null);

    public Task PutAsync(Guid connectionId, Guid storeId, string yearMonth, string folderId, CancellationToken ct = default)
    {
        _entries[(connectionId, storeId, yearMonth)] = folderId;
        return Task.CompletedTask;
    }
}
