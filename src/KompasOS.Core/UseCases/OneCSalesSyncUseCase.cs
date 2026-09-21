using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// FAZA 6 / Y-44 — 1C satış sinxronizasiyası (Python <c>erp/sales.py</c> + <c>matching.py</c> portu).
///
/// <para>
/// <b>Nə sınmışdı:</b> üç konnektorun <c>SyncSalesPointsAsync</c>-i bir log yazıb
/// <c>Task.CompletedTask</c> qaytarırdı — «1C sinxron başladı» yazılır, HEÇ NƏ baş vermir,
/// çağıran isə UĞUR alırdı. Xal hesablanmaz, satış icmalı boş qalar və heç bir xəta
/// görünməzdi.
/// </para>
///
/// <para>
/// <b>Sıra kritikdir:</b> sənədlər ƏVVƏLCƏ yazılır, kursor ANDAN SONRA irəliləyir. Əks sıra
/// (kursoru əvvəl yazmaq) yazma uğursuz olanda həmin səhifəni əbədi atlayardı — satışlar
/// səssizcə itərdi və heç bir sayğac bunu göstərməzdi.
/// </para>
///
/// <para>
/// <b>Səhifə həddi (<c>ERP_SYNC_MAX_PAGES_PER_RUN</c>) qəsdən var:</b> ilk dövr bütün tarixi
/// çəkə bilər. Hədsiz dövr bir gecə saatlarla işləyər, 1C serverini yükləyər və texniki
/// fasiləyə düşərdi. Hədd sənədləri ATMIR — dövrü kəsir, kursor qaldığı yerdə qalır və
/// növbəti dövr davam edir.
/// </para>
/// </summary>
public sealed class OneCSalesSyncUseCase
{
    private readonly IOneCMatchDirectory _directory;
    private readonly ISalesTransactionRepository _sales;
    private readonly IErpSyncCursorStore _cursors;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public OneCSalesSyncUseCase(
        IOneCMatchDirectory directory,
        ISalesTransactionRepository sales,
        IErpSyncCursorStore cursors,
        ISystemLimits limits,
        IServerClock clock,
        IAuditLog audit)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _sales = sales ?? throw new ArgumentNullException(nameof(sales));
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// Bir 1C serverinin satışlarını sinxronlaşdırır.
    /// </summary>
    public async Task<OneCSyncReport> SyncServerAsync(
        TenantScope scope, IOneCConnector connector, OneCServerConnection connection,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (connector is null) throw new ArgumentNullException(nameof(connector));
        if (connection is null) throw new ArgumentNullException(nameof(connection));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var pageSize = await LimitAsync(scope, SystemLimitKey.ErpSyncPageSize, 500, ct).ConfigureAwait(false);
        var maxPages = await LimitAsync(scope, SystemLimitKey.ErpSyncMaxPagesPerRun, 10, ct).ConfigureAwait(false);

        var cursor = await _cursors.LoadAsync(scope, connection.ServerId, ct).ConfigureAwait(false);
        var fetched = 0;
        var inserted = 0;
        var needsReview = 0;
        var pages = 0;
        var truncated = false;

        try
        {
            while (pages < maxPages)
            {
                ct.ThrowIfCancellationRequested();

                var page = await connector
                    .FetchSalesAsync(connection, cursor, pageSize, ct).ConfigureAwait(false);
                pages++;

                // Sərhəd saniyəsi təkrarı BURADA süzülür — konnektor yalnız 1C-nin dediyini
                // qaytarır, qayda isə tək yerdə yaşayır (üç konnektorda təkrarlansaydı biri
                // düzəldilib digəri arxada qalardı).
                var fresh = cursor.NewRecords(page);
                if (fresh.Count == 0)
                {
                    // Səhifə gəldi, lakin hamısı təkrardır → mənbədə yeni sənəd yoxdur.
                    break;
                }

                fetched += fresh.Count;

                var matched = new List<MatchedSale>(fresh.Count);
                foreach (var record in fresh)
                    matched.Add(await MatchAsync(scope, connection.ServerId, record, ct).ConfigureAwait(false));

                needsReview += matched.Count(m => NeedsReview(m.Confidence));

                // ÖNCƏ yazma, SONRA kursor — bax sinif şərhi.
                inserted += await _sales
                    .InsertBatchAsync(scope, connection.ServerId, matched, ct).ConfigureAwait(false);

                cursor = cursor.Advanced(fresh);
                await _cursors.SaveAsync(scope, connection.ServerId, cursor, ct).ConfigureAwait(false);

                // Tam olmayan səhifə = mənbə tükəndi.
                if (page.Count < pageSize) break;

                if (pages >= maxPages) truncated = true;
            }

            await _cursors.MarkSuccessAsync(scope, connection.ServerId, now, ct).ConfigureAwait(false);
            await _audit.WriteAsync(
                $"erp.sync.ok:{connection.ServerName}:fetched={fetched}:inserted={inserted}:review={needsReview}",
                // AKTOR `null` — sinxronizasiya SİSTEM əməliyyatıdır, insan aktoru yoxdur.
                // `Guid.Empty` belə işçi olmadığı üçün `audit_logs_actor_id_fkey`-i pozur
                // və audit yazısı istisna udmadığından BÜTÜN sinxronizasiyanı uğursuz edir.
                null, scope, ct).ConfigureAwait(false);

            return new OneCSyncReport(
                connection.ServerId, fetched, inserted, needsReview, pages, truncated, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Uğursuzluq SÜKUTLA udulmur: sətir `erp_servers`-ə yazılır (ekranda görünür)
            // və audit izi qalır. Kursor isə OLDUĞU YERDƏ qalır — növbəti dövr həmin
            // səhifədən davam edir, sənəd atlanmır.
            await _cursors
                .MarkFailureAsync(scope, connection.ServerId, ex.Message, now, ct).ConfigureAwait(false);
            await _audit.WriteAsync(
                // AKTOR `null` — yuxarıdakı eyni səbəb. Burada nəticə daha pisdir: FK
                // pozuntusu ƏSL sinxronizasiya xətasını əvəz edib gizlədərdi.
                $"erp.sync.failed:{connection.ServerName}:{ex.GetType().Name}", null, scope, ct)
                .ConfigureAwait(false);

            return new OneCSyncReport(
                connection.ServerId, fetched, inserted, needsReview, pages, truncated, ex.Message);
        }
    }

    /// <summary>
    /// Bir sənədi işçi/mağazaya bağlayır (bölmə 6 ardıcıllığı).
    ///
    /// <list type="number">
    ///   <item>mağaza: <c>(server_id, one_c_store_code)</c> → tapılmasa UNASSIGNED
    ///   (işçini axtarmağın mənası yoxdur: eyni satıcı ID-si başqa serverdə BAŞQA adamdır)</item>
    ///   <item>işçi: <c>(store_id, one_c_seller_id)</c> → EXACT_MATCH</item>
    ///   <item>fallback: ad oxşarlığı, YALNIZ həmin mağazanın işçiləri arasında → LOW_CONFIDENCE</item>
    ///   <item>heç biri → UNASSIGNED</item>
    /// </list>
    /// </summary>
    internal async Task<MatchedSale> MatchAsync(
        TenantScope scope, Guid serverId, OneCSaleRecord record, CancellationToken ct)
    {
        var storeId = await _directory
            .StoreForAsync(scope, serverId, record.StoreCode, ct).ConfigureAwait(false);

        if (storeId is null)
            // Xəritələnməmiş mağaza KONFİQURASİYA boşluğudur. Sənəd İTMİR: növbədə qalır və
            // xəritələmə düzələndə əl ilə təyin olunur.
            return new MatchedSale(record, MatchConfidence.Unassigned, null, null,
                $"«{record.StoreCode}» mağaza kodu bu serverə bağlı heç bir mağazaya uyğun " +
                "gəlmir — Server↔Mağaza xəritələməsini yoxlayın.");

        if (!string.IsNullOrWhiteSpace(record.SellerCode))
        {
            var employeeId = await _directory
                .EmployeeBySellerCodeAsync(scope, storeId.Value, record.SellerCode!, ct).ConfigureAwait(false);
            if (employeeId is not null)
                return new MatchedSale(record, MatchConfidence.ExactMatch, employeeId, storeId,
                    "1C satıcı ID-si üzrə dəqiq uyğunluq.");
        }

        return await MatchByNameAsync(scope, record, storeId.Value, ct).ConfigureAwait(false);
    }

    private async Task<MatchedSale> MatchByNameAsync(
        TenantScope scope, OneCSaleRecord record, Guid storeId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(record.SellerName))
            return new MatchedSale(record, MatchConfidence.Unassigned, null, storeId,
                $"1C satıcı ID-si («{record.SellerCode ?? "—"}») heç bir işçiyə bağlanmayıb " +
                "və sənəddə satıcı adı yoxdur.");

        var people = await _directory.EmployeesInStoreAsync(scope, storeId, ct).ConfigureAwait(false);
        var scored = people
            .Select(p => (p.EmployeeId, p.FullName, Score: OneCNameMatcher.Similarity(record.SellerName, p.FullName)))
            .OrderByDescending(c => c.Score)
            .ToList();

        if (scored.Count == 0)
            return new MatchedSale(record, MatchConfidence.Unassigned, null, storeId,
                $"«{record.SellerName}» adına uyğun aktiv işçi tapılmadı.");

        // Hədd və marja HƏR SƏTİRDƏ oxunur: dövr uzun sürür və Root dəyəri onun ORTASINDA
        // dəyişə bilər. Oxu ucuzdur, səhv təyinat isə bahalıdır (yanlış işçiyə satış xalı).
        var threshold = await LimitDecimalAsync(scope, SystemLimitKey.ErpNameMatchThreshold, 0.87m, ct)
            .ConfigureAwait(false);
        var margin = await LimitDecimalAsync(scope, SystemLimitKey.ErpMatchAmbiguityMargin, 0.05m, ct)
            .ConfigureAwait(false);

        var best = scored[0];
        if ((decimal)best.Score < threshold)
            return new MatchedSale(record, MatchConfidence.Unassigned, null, storeId,
                $"«{record.SellerName}» adı heç bir işçiyə kifayət qədər yaxın deyil " +
                $"(ən yaxını «{best.FullName}», {best.Score:P0}).");

        var runnerUp = scored.Count > 1 ? scored[1] : default;
        if (scored.Count > 1 && (decimal)(best.Score - runnerUp.Score) < margin)
            // Təxmin etmək boş buraxmaqdan bahadır — seçim insana buraxılır.
            return new MatchedSale(record, MatchConfidence.Unassigned, null, storeId,
                $"«{record.SellerName}» adı iki işçiyə eyni dərəcədə uyğundur " +
                $"(«{best.FullName}» və «{runnerUp.FullName}») — seçim əl ilə edilməlidir.");

        return new MatchedSale(record, MatchConfidence.LowConfidenceMatch, best.EmployeeId, storeId,
            $"Ad oxşarlığı ilə uyğunlaşdırıldı («{best.FullName}», {best.Score:P0}) — təsdiq tələb olunur.");
    }

    /// <summary>«Şübhəli/Təyin olunmamış» növbəsinə düşürmü (bölmə 6).</summary>
    internal static bool NeedsReview(MatchConfidence confidence)
        => confidence is MatchConfidence.Unassigned or MatchConfidence.LowConfidenceMatch;

    private async Task<int> LimitAsync(TenantScope scope, SystemLimitKey key, int fallback, CancellationToken ct)
    {
        var value = await _limits.GetIntAsync(scope, key, ct).ConfigureAwait(false);
        // 0 burada «limitsiz» DEYİL: səhifəsiz sorğu bütün tarixi bir dəfəyə çəkərdi.
        return value > 0 ? value : fallback;
    }

    private async Task<decimal> LimitDecimalAsync(
        TenantScope scope, SystemLimitKey key, decimal fallback, CancellationToken ct)
    {
        var value = await _limits.GetDecimalAsync(scope, key, ct).ConfigureAwait(false);
        return value > 0m ? value : fallback;
    }
}

/// <summary>
/// Bir serverin bir sinxronizasiya dövrünün YEKUNU.
/// </summary>
/// <param name="Fetched">Gətirilən YENİ sənəd sayı (sərhəd təkrarları çıxılmış).</param>
/// <param name="Inserted">DB-yə ƏSLİNDƏ əlavə olunan sətir (idempotent təkrarlar sayılmır).</param>
/// <param name="NeedsReview">«Şübhəli/Təyin olunmamış» növbəsinə düşən sətir sayı.</param>
/// <param name="Truncated">Səhifə həddinə görə dövr kəsildimi — qalıq növbəti dövrdə gələcək.</param>
/// <param name="Error">Uğursuzluq səbəbi; uğurlu dövrdə <c>null</c>.</param>
public sealed record OneCSyncReport(
    Guid ServerId, int Fetched, int Inserted, int NeedsReview, int Pages, bool Truncated, string? Error)
{
    public bool Failed => Error is not null;
}
