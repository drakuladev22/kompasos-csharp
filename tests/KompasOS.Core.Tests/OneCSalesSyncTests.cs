using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Integrations;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-44 — 1C satış sinxronizasiyası.
///
/// <para>
/// <b>Nə sınmışdı:</b> üç konnektorun <c>SyncSalesPointsAsync</c>-i bir log yazıb
/// <c>Task.CompletedTask</c> qaytarırdı — «1C sinxron başladı» yazılır, HEÇ NƏ baş vermir,
/// çağıran isə UĞUR alırdı. Xal hesablanmaz, satış icmalı boş qalar və heç bir xəta
/// görünməzdi.
/// </para>
/// </summary>
public class OneCSalesSyncTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-4444-4444-4444-000000000044");
    private static readonly Guid Server = Guid.Parse("bbbbbbbb-4444-4444-4444-000000000044");
    private static readonly Guid Store = Guid.Parse("cccccccc-4444-4444-4444-000000000044");
    private static readonly Guid Elvin = Guid.Parse("dddddddd-4444-4444-4444-000000000044");
    private static readonly Guid Elnur = Guid.Parse("eeeeeeee-4444-4444-4444-000000000044");
    private static readonly TenantScope Scope = TenantScope.ForTests(Tenant);
    private static readonly DateTimeOffset T0 = new(2026, 9, 4, 12, 0, 0, TimeSpan.Zero);

    // ─────────────── kursor: pul itkisinin qarşısı ───────────────

    /// <summary>
    /// Kursor <c>&gt;=</c> ilə irəliləyir və sərhəd sənədlərini YADDA SAXLAYIR. <c>&gt;</c>
    /// olsaydı, son sənədlə eyni saniyədə yazılmış digər çeklər həmişəlik atlanardı və
    /// işçinin premiyasından İTƏRDİ.
    /// </summary>
    [Fact]
    public void Cursor_remembers_boundary_documents_so_same_second_sales_are_not_lost()
    {
        var second = new DateTimeOffset(2026, 9, 4, 10, 0, 0, TimeSpan.Zero);
        var batch = new[]
        {
            Sale("D-1", second.AddMinutes(-5)),
            Sale("D-2", second),
            Sale("D-3", second),   // EYNİ saniyə
        };

        var cursor = SyncCursor.Initial.Advanced(batch);

        Assert.Equal(second, cursor.LastDocumentAt);
        Assert.Equal(new[] { "D-2", "D-3" }.OrderBy(x => x), cursor.BoundaryDocumentIds.OrderBy(x => x));

        // Növbəti dövr `>=` ilə həmin saniyəni yenidən gətirir — təkrarlar süzülür,
        // YENİ sənəd isə keçir.
        var nextPage = new[] { Sale("D-2", second), Sale("D-3", second), Sale("D-4", second) };
        var fresh = cursor.NewRecords(nextPage);

        Assert.Equal(new[] { "D-4" }, fresh.Select(r => r.DocumentId));
    }

    /// <summary>
    /// Boş partiya kursoru DƏYİŞMİR — irəli sürsəydi, sonradan gələn gec-yazılmış sənədləri
    /// atlaya bilərdi.
    /// </summary>
    [Fact]
    public void An_empty_batch_does_not_advance_the_cursor()
    {
        var cursor = SyncCursor.Initial.Advanced(new[] { Sale("D-1", T0) });
        var after = cursor.Advanced(Array.Empty<OneCSaleRecord>());

        Assert.Equal(cursor.LastDocumentAt, after.LastDocumentAt);
        Assert.Equal(cursor.BoundaryDocumentIds, after.BoundaryDocumentIds);
        Assert.Equal(0, after.LastBatchSize);
    }

    /// <summary>Eyni sərhəd saniyəsində qalanda ƏVVƏLKİ ID-lər UNUDULMUR.</summary>
    [Fact]
    public void Staying_in_the_same_boundary_second_keeps_earlier_ids()
    {
        var second = T0;
        var cursor = SyncCursor.Initial.Advanced(new[] { Sale("D-1", second) });
        var after = cursor.Advanced(new[] { Sale("D-2", second) });

        Assert.Contains("D-1", after.BoundaryDocumentIds);
        Assert.Contains("D-2", after.BoundaryDocumentIds);
    }

    // ─────────────── sahə oxuma: səssiz sıfır məbləğ ───────────────

    [Theory]
    [InlineData("1234.56", 1234.56)]
    [InlineData("1234,56", 1234.56)]      // onluq vergül — 1C-nin regional ixracı
    [InlineData("1 234,56", 1234.56)]     // boşluq minlik ayırıcı
    [InlineData("1,234.56", 1234.56)]     // hər ikisi varsa vergül MİNLİKdir
    [InlineData("0", 0)]
    public void Amounts_are_read_across_regional_formats(string raw, double expected)
        => Assert.Equal((decimal)expected, OneCFieldReader.ToDecimal(raw, "D-1"));

    /// <summary>
    /// Bölünməyən boşluq (U+00A0) — Excel və 1C ixracı minlik ayırıcısı kimi məhz onu yazır
    /// və adi boşluq süzgəci onu TUTMUR.
    /// </summary>
    [Fact]
    public void Non_breaking_space_is_treated_as_a_thousands_separator()
        => Assert.Equal(1234.56m, OneCFieldReader.ToDecimal("1 234,56", "D-1"));

    /// <summary>
    /// Rəqəm olmayan məbləğ SÜKUTLA 0 olmur — sıfır məbləğ satışı «pulsuz» göstərər və
    /// işçinin xalını yeyərdi.
    /// </summary>
    [Fact]
    public void A_non_numeric_amount_is_rejected_loudly()
        => Assert.Throws<ErpProtocolException>(() => OneCFieldReader.ToDecimal("iki min", "D-1"));

    /// <summary>Boş məcburi sahə də sükutla keçmir.</summary>
    [Fact]
    public void A_missing_required_field_is_rejected_loudly()
        => Assert.Throws<ErpProtocolException>(() => OneCFieldReader.RequiredText(" ", "Sklad_Key", "D-1"));

    [Fact]
    public void Local_date_formats_are_accepted_when_configured()
    {
        var parsed = OneCFieldReader.ToDateTime(
            "14.08.2026 19:30", "D-1", new[] { "dd.MM.yyyy HH:mm" });

        Assert.Equal(new DateTimeOffset(2026, 8, 14, 19, 30, 0, TimeSpan.Zero), parsed);
    }

    // ─────────────── ad uyğunlaşdırması: səhv işçiyə pul ───────────────

    /// <summary>Transliterasiya: «Aliyev» ↔ «Əliyev» eyni adamdır.</summary>
    [Fact]
    public void Transliteration_makes_latin_and_azerbaijani_spellings_match()
        => Assert.Equal(1.0, OneCNameMatcher.Similarity("Aliyev Elvin", "Əliyev Elvin"), 3);

    /// <summary>Söz sırası fərqi uyğunluğu POZMUR — 1C-də sıra konfiqurasiyadan asılıdır.</summary>
    [Fact]
    public void Word_order_does_not_break_the_match()
        => Assert.Equal(1.0, OneCNameMatcher.Similarity("Elvin Əliyev", "Əliyev Elvin"), 3);

    /// <summary>Qohum adlar TAM uyğun sayılmır — «Elvin» ≠ «Elnur».</summary>
    [Fact]
    public void Similar_but_different_names_do_not_reach_full_similarity()
    {
        var score = OneCNameMatcher.Similarity("Əliyev Elvin", "Əliyev Elnur");
        Assert.True(score < 1.0, $"Gözlənilirdi ki, fərqli adlar 1.0 vermir; alındı {score}");
        Assert.True(score > 0.5, "Eyni soyad onsuz da yüksək oxşarlıq verir — hədd bunu süzür.");
    }

    // ─────────────── uyğunlaşdırma qaydası ───────────────

    /// <summary>Satıcı ID-si üzrə dəqiq uyğunluq — ad təxmininə ehtiyac qalmır.</summary>
    [Fact]
    public async Task An_exact_seller_code_match_wins()
    {
        var (uc, _) = Build();
        var result = await uc.MatchAsync(Scope, Server, Sale("D-1", T0, sellerCode: "S-100"), default);

        Assert.Equal(MatchConfidence.ExactMatch, result.Confidence);
        Assert.Equal(Elvin, result.EmployeeId);
        Assert.Equal(Store, result.StoreId);
    }

    /// <summary>
    /// Xəritələnməmiş mağaza sənədi İTİRMİR — «Təyin olunmayıb» növbəsində qalır və səbəb
    /// operatoru DÜZGÜN yerə (Server↔Mağaza xəritələməsi) göndərir.
    /// </summary>
    [Fact]
    public async Task An_unmapped_store_code_yields_unassigned_with_an_actionable_reason()
    {
        var (uc, _) = Build();
        var result = await uc.MatchAsync(
            Scope, Server, Sale("D-1", T0, storeCode: "NAMƏLUM"), default);

        Assert.Equal(MatchConfidence.Unassigned, result.Confidence);
        Assert.Null(result.EmployeeId);
        Assert.Contains("xəritələməsini yoxlayın", result.Reason, StringComparison.Ordinal);
    }

    /// <summary>Ad fallback-ı LOW_CONFIDENCE verir — dərhal təsdiqlənmiş sayılmır.</summary>
    [Fact]
    public async Task A_name_fallback_match_is_marked_low_confidence()
    {
        var (uc, _) = Build();
        var result = await uc.MatchAsync(
            Scope, Server, Sale("D-1", T0, sellerCode: "YOX", sellerName: "Aliyev Elvin"), default);

        Assert.Equal(MatchConfidence.LowConfidenceMatch, result.Confidence);
        Assert.Equal(Elvin, result.EmployeeId);
        Assert.True(OneCSalesSyncUseCase.NeedsReview(result.Confidence));
    }

    /// <summary>
    /// İKİ namizəd bir-birinə çox yaxındırsa nəticə QƏBUL EDİLMİR — təxmin etmək boş
    /// buraxmaqdan bahadır (səhv uyğunlaşma bir işçinin satışını digərinin premiyasına yazır).
    /// </summary>
    [Fact]
    public async Task Two_equally_close_candidates_are_left_for_a_human()
    {
        var (uc, _) = Build(employees: new[]
        {
            (Elvin, "Əliyev Elvin"),
            (Elnur, "Aliyev Elvin"),   // faktiki olaraq eyni normallaşmış ad
        });

        var result = await uc.MatchAsync(
            Scope, Server, Sale("D-1", T0, sellerCode: "YOX", sellerName: "Əliyev Elvin"), default);

        Assert.Equal(MatchConfidence.Unassigned, result.Confidence);
        Assert.Contains("əl ilə edilməlidir", result.Reason, StringComparison.Ordinal);
    }

    /// <summary>Satıcı adı yoxdursa fallback ÜMUMİYYƏTLƏ işləmir.</summary>
    [Fact]
    public async Task Without_a_seller_name_there_is_no_fallback_guessing()
    {
        var (uc, _) = Build();
        var result = await uc.MatchAsync(
            Scope, Server, Sale("D-1", T0, sellerCode: "YOX", sellerName: null), default);

        Assert.Equal(MatchConfidence.Unassigned, result.Confidence);
        Assert.Null(result.EmployeeId);
    }

    // ─────────────── dövr ───────────────

    /// <summary>
    /// Sənədlər yazılır, sonra kursor irəliləyir. Sıra tərsinə olsaydı, yazma uğursuz
    /// olanda həmin səhifə ƏBƏDİ atlanardı.
    /// </summary>
    [Fact]
    public async Task A_successful_run_writes_sales_then_advances_the_cursor()
    {
        var (uc, ctx) = Build();
        var connector = new StubConnector(new[]
        {
            new[] { Sale("D-1", T0, sellerCode: "S-100"), Sale("D-2", T0.AddMinutes(1), sellerCode: "S-100") },
        });

        var report = await uc.SyncServerAsync(Scope, connector, Connection(), default);

        Assert.False(report.Failed);
        Assert.Equal(2, report.Fetched);
        Assert.Equal(2, report.Inserted);
        Assert.Equal(2, ctx.Sales.Written.Count);
        Assert.Equal(T0.AddMinutes(1), ctx.Cursors.Saved!.LastDocumentAt);
        Assert.Equal(1, ctx.Cursors.SuccessCount);
    }

    /// <summary>
    /// Yazma uğursuz olanda kursor İRƏLİLƏMİR — növbəti dövr həmin səhifədən davam edir,
    /// sənəd atlanmır. Uğursuzluq həm `erp_servers`-ə, həm auditə düşür.
    /// </summary>
    [Fact]
    public async Task A_write_failure_leaves_the_cursor_untouched()
    {
        var (uc, ctx) = Build();
        ctx.Sales.ThrowOnWrite = true;
        var connector = new StubConnector(new[] { new[] { Sale("D-1", T0, sellerCode: "S-100") } });

        var report = await uc.SyncServerAsync(Scope, connector, Connection(), default);

        Assert.True(report.Failed);
        Assert.Null(ctx.Cursors.Saved);
        Assert.Equal(1, ctx.Cursors.FailureCount);
    }

    /// <summary>
    /// Səhifə həddi dövrü KƏSİR, sənədləri atmır — qalıq növbəti dövrdə gəlir və bu,
    /// hesabatda GÖRÜNÜR.
    /// </summary>
    [Fact]
    public async Task The_page_cap_truncates_the_run_visibly()
    {
        var (uc, ctx) = Build(limits: new TestAnnualLeave.OverrideLimits(
            (SystemLimitKey.ErpSyncPageSize, "2"),
            (SystemLimitKey.ErpSyncMaxPagesPerRun, "1")));

        var connector = new StubConnector(new[]
        {
            new[] { Sale("D-1", T0, sellerCode: "S-100"), Sale("D-2", T0.AddMinutes(1), sellerCode: "S-100") },
            new[] { Sale("D-3", T0.AddMinutes(2), sellerCode: "S-100") },
        });

        var report = await uc.SyncServerAsync(Scope, connector, Connection(), default);

        Assert.True(report.Truncated);
        Assert.Equal(1, report.Pages);
        Assert.Equal(2, report.Fetched);
    }

    /// <summary>
    /// TAM səhifə gəlir, lakin hamısı sərhəd təkrarıdır → dövr DAYANIR. Səhifə ölçüsü
    /// qəsdən 1-dir: əks halda «natamam səhifə = mənbə tükəndi» qaydası daha əvvəl işə
    /// düşür və təkrar yolu yoxlanılmamış qalardı.
    /// </summary>
    [Fact]
    public async Task A_full_page_of_only_duplicates_ends_the_run()
    {
        var (uc, ctx) = Build(limits: new TestAnnualLeave.OverrideLimits(
            (SystemLimitKey.ErpSyncPageSize, "1")));
        var repeated = new[] { Sale("D-1", T0, sellerCode: "S-100") };
        var connector = new StubConnector(new[] { repeated, repeated, repeated });

        var report = await uc.SyncServerAsync(Scope, connector, Connection(), default);

        Assert.Equal(1, report.Fetched);
        Assert.Equal(2, connector.Calls);   // ikinci səhifə tam təkrar → dayandı
    }

    // ─────────────── qoşqu ───────────────

    private static OneCSaleRecord Sale(
        string id, DateTimeOffset at, string? sellerCode = null, string? sellerName = null,
        string storeCode = "MAG-1", decimal amount = 100m)
        => new(id, at, sellerCode, sellerName, storeCode, amount);

    private static OneCServerConnection Connection()
        => new(Server, Tenant, "Test 1C", "host", 80, false, "base", "user", "pwd",
            OneCDocumentMapping.Default);

    private static (OneCSalesSyncUseCase Uc, Ctx Ctx) Build(
        (Guid, string)[]? employees = null, ISystemLimits? limits = null)
    {
        var ctx = new Ctx
        {
            Directory = new StubDirectory(employees ?? new[] { (Elvin, "Əliyev Elvin") }),
        };
        var uc = new OneCSalesSyncUseCase(
            ctx.Directory, ctx.Sales, ctx.Cursors,
            limits ?? new DefaultOnlySystemLimits(), new FixedClock(), new NoopAudit());
        return (uc, ctx);
    }

    private sealed class Ctx
    {
        public StubDirectory Directory { get; set; } = null!;
        public RecordingSales Sales { get; } = new();
        public RecordingCursors Cursors { get; } = new();
    }

    private sealed class StubConnector : IOneCConnector
    {
        private readonly IReadOnlyList<OneCSaleRecord[]> _pages;
        public StubConnector(IReadOnlyList<OneCSaleRecord[]> pages) => _pages = pages;

        public int Calls { get; private set; }
        public string TypeCode => "Stub";

        public Task<OneCConnectionTest> TestConnectionAsync(
            OneCServerConnection connection, CancellationToken ct = default)
            => Task.FromResult(new OneCConnectionTest(true, "ok", null, 1));

        public Task<IReadOnlyList<OneCSaleRecord>> FetchSalesAsync(
            OneCServerConnection connection, SyncCursor cursor, int pageSize, CancellationToken ct = default)
        {
            var page = Calls < _pages.Count ? _pages[Calls] : Array.Empty<OneCSaleRecord>();
            Calls++;
            return Task.FromResult<IReadOnlyList<OneCSaleRecord>>(page);
        }
    }

    private sealed class StubDirectory : IOneCMatchDirectory
    {
        private readonly IReadOnlyList<(Guid, string)> _employees;
        public StubDirectory(IReadOnlyList<(Guid, string)> employees) => _employees = employees;

        public Task<Guid?> StoreForAsync(TenantScope scope, Guid serverId, string storeCode, CancellationToken ct = default)
            => Task.FromResult(storeCode == "MAG-1" ? Store : (Guid?)null);

        public Task<Guid?> EmployeeBySellerCodeAsync(TenantScope scope, Guid storeId, string sellerCode, CancellationToken ct = default)
            => Task.FromResult(sellerCode == "S-100" ? Elvin : (Guid?)null);

        public Task<IReadOnlyList<(Guid EmployeeId, string FullName)>> EmployeesInStoreAsync(
            TenantScope scope, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<(Guid, string)>>(_employees.ToList());
    }

    private sealed class RecordingSales : ISalesTransactionRepository
    {
        public List<MatchedSale> Written { get; } = new();
        public bool ThrowOnWrite { get; set; }

        public Task<int> InsertBatchAsync(
            TenantScope scope, Guid serverId, IReadOnlyList<MatchedSale> sales, CancellationToken ct = default)
        {
            if (ThrowOnWrite) throw new InvalidOperationException("baza əlçatmazdır");
            Written.AddRange(sales);
            return Task.FromResult(sales.Count);
        }
    }

    private sealed class RecordingCursors : IErpSyncCursorStore
    {
        public SyncCursor? Saved { get; private set; }
        public int SuccessCount { get; private set; }
        public int FailureCount { get; private set; }

        public Task<SyncCursor> LoadAsync(TenantScope scope, Guid serverId, CancellationToken ct = default)
            => Task.FromResult(Saved ?? SyncCursor.Initial);

        public Task SaveAsync(TenantScope scope, Guid serverId, SyncCursor cursor, CancellationToken ct = default)
        { Saved = cursor; return Task.CompletedTask; }

        public Task MarkSuccessAsync(TenantScope scope, Guid serverId, DateTimeOffset at, CancellationToken ct = default)
        { SuccessCount++; return Task.CompletedTask; }

        public Task MarkFailureAsync(TenantScope scope, Guid serverId, string error, DateTimeOffset at, CancellationToken ct = default)
        { FailureCount++; return Task.CompletedTask; }
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
