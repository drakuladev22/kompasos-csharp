using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ShiftHandoff;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-17 qalığı — növbə təhvili qeydinin YAZMA yolu (Python
/// <c>application/use_cases/shift_handoff.py</c> köçürməsi).
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> ekran təhvil qeydlərini GÖSTƏRİRDİ, lakin işçi nə yeni qeyd
/// yaza, nə də mövcud qeydi qəbul edə bilirdi — portda yalnız oxu metodu vardı, use case isə
/// ümumiyyətlə yox idi. Aşağıdakılar Python-dan çıxarılan qaydaların HƏR BİRİNİ kilidləyir:
/// öz qeydini özü qəbul edə bilməmək, təkrar qəbul, mağaza sərhədi, görünmə pəncərəsi,
/// Root uzunluq həddi və audit izinə qeydin MƏTNİNİN düşməməsi.
/// </para>
/// </summary>
public class ShiftHandoffUseCaseTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("11111111-1111-1111-1111-1111111111b2");
    private static readonly Guid StoreA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid StoreB = Guid.Parse("22222222-2222-2222-2222-2222222222b2");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherEmployee = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset Now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    // ─────────────────── qeyd yazma ───────────────────

    [Fact]
    public async Task Qeyd_yazilir_ve_muellif_isci_olur()
    {
        var (uc, repo, audit) = Build();

        var result = await uc.LeaveNoteAsync(
            Scope(StoreA), TenantA, StoreA, Employee, "Kassada 20 ₼ artıqlıq var");

        Assert.Equal(ShiftHandoffOutcome.Ok, result.Outcome);
        var saved = Assert.Single(repo.Rows);
        Assert.Equal(Employee, saved.AuthorEmployeeId);
        Assert.Equal(StoreA, saved.StoreId);
        Assert.Equal("Kassada 20 ₼ artıqlıq var", saved.Note);
        // İş günü SERVER vaxtından götürülür — lokal saat istifadə olunmur.
        Assert.Equal(new DateOnly(2026, 8, 30), saved.WorkDate);
        Assert.Contains(audit.Actions, a => a.StartsWith("shift_handoff.note.left:", StringComparison.Ordinal));
    }

    /// <summary>
    /// Qeydin MƏTNİ audit izinə DÜŞMÜR — yalnız uzunluğu. Qeyd kassa məbləği kimi həssas
    /// məlumat daşıya bilər, audit jurnalı isə ondan geniş auditoriyaya açıqdır.
    /// </summary>
    [Fact]
    public async Task Audit_izine_qeydin_metni_yazilmir_yalniz_uzunlugu()
    {
        var (uc, _, audit) = Build();

        await uc.LeaveNoteAsync(Scope(StoreA), TenantA, StoreA, Employee, "480 AZN seyfdə");

        // FLAKY FIX: əvvəl «480» axtarılırdı. Audit sətri
        // `shift_handoff.note.left:{Guid}:len=14` formasındadır və TƏSADÜFİ Guid-in
        // hex-ində «480» ardıcıllığı çıxa bilər — test ~1-2% hallarda səbəbsiz sınırdı
        // (bu, ölçülüb: eyni dəstin ardıcıl qaçışlarında bir dəfə qırmızı oldu).
        //
        // İndi yoxlama qeydin HƏRF hissəsinə baxır: Guid yalnız hex (0-9a-f) daşıyır,
        // ona görə «AZN»/«seyfdə» heç vaxt təsadüfən uyğun gələ bilməz. Testin əsl
        // niyyəti də elə budur — qeydin MƏTNİ audit izinə düşməsin.
        Assert.DoesNotContain(audit.Actions, a => a.Contains("AZN", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(audit.Actions, a => a.Contains("seyfdə", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(audit.Actions, a => a.Contains(":len=14", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bos_qeyd_qebul_edilmir()
    {
        var (uc, repo, _) = Build();

        var result = await uc.LeaveNoteAsync(Scope(StoreA), TenantA, StoreA, Employee, "   ");

        Assert.Equal(ShiftHandoffOutcome.EmptyNote, result.Outcome);
        Assert.Empty(repo.Rows);
    }

    /// <summary>Yuxarı hədd Root parametridir (<c>SHIFT_HANDOFF_NOTE_MAX_CHARS</c>) — sinifdə
    /// sabit tavan onun mənasını itirərdi. Nəticə həddi ÖZÜ daşıyır ki, ekran «neçə simvola
    /// qədər qısaldım» sualına cavab verə bilsin.</summary>
    [Fact]
    public async Task Root_heddinden_uzun_qeyd_redd_edilir()
    {
        var (uc, repo, _) = Build(limits: new FixedLimits(noteMaxChars: 20, visibilityHours: 12));

        var result = await uc.LeaveNoteAsync(
            Scope(StoreA), TenantA, StoreA, Employee, new string('x', 21));

        Assert.Equal(ShiftHandoffOutcome.NoteTooLong, result.Outcome);
        Assert.Equal(20, result.MaxNoteLength);
        Assert.Empty(repo.Rows);
    }

    /// <summary>Başqa filialın növbə sırasına qeyd yazmaq təhvil zəncirini yalançı edərdi —
    /// orada heç kim işləməyib. Qapı struktur qapıdır (fail-closed istisna).</summary>
    [Fact]
    public async Task Basqa_filiala_qeyd_yazila_bilmir()
    {
        var (uc, repo, _) = Build();

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.LeaveNoteAsync(Scope(StoreA), TenantA, StoreB, Employee, "Yad filialın qeydi"));

        Assert.Empty(repo.Rows);
    }

    /// <summary>Görünmə pəncərəsi <c>created_at</c>-dan hesablanır: sürüşmüş saatla yazılan
    /// qeyd növbəti işçiyə heç görünməyə bilər — sükutla itən qeyd əvəzinə açıq imtina.</summary>
    [Fact]
    public async Task Etibarsiz_server_saati_ile_qeyd_yazilmir()
    {
        var (uc, repo, _) = Build(clock: new FixedClock(Now, TimeTrustLevel.Untrusted));

        var result = await uc.LeaveNoteAsync(Scope(StoreA), TenantA, StoreA, Employee, "Kassa qeydi");

        Assert.Equal(ShiftHandoffOutcome.UntrustedClock, result.Outcome);
        Assert.Empty(repo.Rows);
    }

    // ─────────────────── qəbul ───────────────────

    [Fact]
    public async Task Novbeti_isci_qeydi_qebul_edir()
    {
        var (uc, repo, audit) = Build();
        var note = repo.Seed(TenantA, StoreA, OtherEmployee, "Anbarda 3 karton", Now.AddHours(-1));

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee);

        Assert.Equal(ShiftHandoffOutcome.Ok, result.Outcome);
        Assert.True(repo.Rows.Single().IsAcknowledged);
        Assert.Equal(Employee, repo.Rows.Single().AcknowledgedBy);
        Assert.Contains(audit.Actions, a => a.StartsWith("shift_handoff.note.acknowledged:", StringComparison.Ordinal));
    }

    /// <summary>Təhvil-qəbulun BÜTÜN mənası iki şəxsin olmasıdır — «özünə təhvil» zənciri
    /// yalançı edərdi.</summary>
    [Fact]
    public async Task Oz_qeydini_ozu_qebul_ede_bilmir()
    {
        var (uc, repo, _) = Build();
        var note = repo.Seed(TenantA, StoreA, Employee, "Öz qeydim", Now.AddHours(-1));

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee);

        Assert.Equal(ShiftHandoffOutcome.SelfAcknowledge, result.Outcome);
        Assert.False(repo.Rows.Single().IsAcknowledged);
    }

    /// <summary>Qəbul BİR DƏFƏ baş verir: ikinci işçi eyni qeydi «yenidən qəbul» etsəydi,
    /// «kim təhvil aldı» sualının cavabı dəyişərdi (audit-kritik sətirdə last-write-wins).</summary>
    [Fact]
    public async Task Artiq_qebul_edilmis_qeyd_ikinci_defe_qebul_edilmir()
    {
        var (uc, repo, _) = Build();
        var note = repo.Seed(TenantA, StoreA, OtherEmployee, "Kassa qeydi", Now.AddHours(-1));
        note.Acknowledge(Employee, Now.AddMinutes(-5));

        var third = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, third);

        Assert.Equal(ShiftHandoffOutcome.AlreadyAcknowledged, result.Outcome);
        Assert.Equal(Employee, repo.Rows.Single().AcknowledgedBy);
    }

    /// <summary>
    /// YARIŞ: oxu ilə yazı arasında başqa terminal eyni qeydi qəbul edir. Şərti UPDATE
    /// <c>false</c> qaytarır — üzərinə YAZILMIR və uduzan tərəf bunu AÇIQ görür.
    /// </summary>
    [Fact]
    public async Task Yarisi_uduzan_qebul_uzerine_yazmir()
    {
        var (uc, repo, audit) = Build();
        var note = repo.Seed(TenantA, StoreA, OtherEmployee, "Kassa qeydi", Now.AddHours(-1));
        // Oxu ilə yazı arasındakı pəncərəni modelləşdirir: repo sətri artıq qəbul edilmiş
        // olur, halbuki use case-in əlindəki nüsxə hələ «gözləyir» vəziyyətindədir.
        repo.OnGet = () => note.Acknowledge(OtherWinner, Now.AddSeconds(-1));

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee);

        Assert.Equal(ShiftHandoffOutcome.AlreadyAcknowledged, result.Outcome);
        Assert.Equal(OtherWinner, repo.Rows.Single().AcknowledgedBy);
        Assert.Contains(audit.Actions, a => a.Contains("race_lost", StringComparison.Ordinal));
    }

    private static readonly Guid OtherWinner = Guid.Parse("66666666-6666-6666-6666-666666666666");

    [Fact]
    public async Task Movcud_olmayan_qeyd_tapilmadi_qaytarir()
    {
        var (uc, _, _) = Build();

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, Guid.NewGuid(), Employee);

        Assert.Equal(ShiftHandoffOutcome.NotFound, result.Outcome);
    }

    /// <summary>Başqa tenant-ın qeydi ÜMUMİYYƏTLƏ görünmür — «tapılmadı» ilə eyni cavab.</summary>
    [Fact]
    public async Task Basqa_tenantin_qeydi_qebul_edilmir()
    {
        var (uc, repo, _) = Build();
        var note = repo.Seed(TenantB, StoreA, OtherEmployee, "Yad tenant", Now.AddHours(-1));

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee);

        Assert.Equal(ShiftHandoffOutcome.NotFound, result.Outcome);
        Assert.False(repo.Rows.Single().IsAcknowledged);
    }

    /// <summary>Başqa filialın təhvilini «qəbul etmək» mənasız, lakin auditdə İZ QOYAN
    /// əməliyyatdır — «kim təhvil aldı» sualı yalan cavab alardı.</summary>
    [Fact]
    public async Task Basqa_filialin_qeydi_qebul_edilmir()
    {
        var (uc, repo, _) = Build();
        var note = repo.Seed(TenantA, StoreB, OtherEmployee, "Yad filial", Now.AddHours(-1));

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee));

        Assert.False(repo.Rows.Single().IsAcknowledged);
    }

    [Fact]
    public async Task Etibarsiz_server_saati_ile_qebul_yazilmir()
    {
        var (uc, repo, _) = Build(clock: new FixedClock(Now, TimeTrustLevel.Untrusted));
        var note = repo.Seed(TenantA, StoreA, OtherEmployee, "Kassa qeydi", Now.AddHours(-1));

        var result = await uc.AcknowledgeAsync(Scope(StoreA), TenantA, note.Id, Employee);

        Assert.Equal(ShiftHandoffOutcome.UntrustedClock, result.Outcome);
        Assert.False(repo.Rows.Single().IsAcknowledged);
    }

    // ─────────────────── oxu süzgəcləri (USE CASE-də, UI-da yox) ───────────────────

    /// <summary>«Öz qeydim deyil» süzgəci: işçi öz yazdığı qeydi qəbul gözləyən sətir kimi
    /// GÖRMÜR — əks halda «qəbul edirəm» düyməsi ona rədd cavabı verərdi.</summary>
    [Fact]
    public async Task Oz_qeydim_pending_siyahisinda_gorunmur()
    {
        var (uc, repo, _) = Build();
        repo.Seed(TenantA, StoreA, Employee, "Mənim qeydim", Now.AddHours(-1));
        repo.Seed(TenantA, StoreA, OtherEmployee, "Başqasının qeydi", Now.AddHours(-1));

        var rows = await uc.PendingForEmployeeAsync(TenantScope.Create(TenantA), StoreA, Employee);

        Assert.Equal("Başqasının qeydi", Assert.Single(rows).Note);
    }

    /// <summary>Görünmə pəncərəsi Root parametridir və HƏR oxunuşda yenidən tətbiq olunur —
    /// hədd dəyişəndə artıq yazılmış qeydlər dərhal yeni qaydaya tabe olur.</summary>
    [Fact]
    public async Task Gorunme_penceresi_use_case_de_tetbiq_olunur()
    {
        var (uc, repo, _) = Build(limits: new FixedLimits(noteMaxChars: 1000, visibilityHours: 2));
        repo.Seed(TenantA, StoreA, OtherEmployee, "Təzə qeyd", Now.AddHours(-1));
        repo.Seed(TenantA, StoreA, OtherEmployee, "Köhnə qeyd", Now.AddHours(-5));

        var rows = await uc.PendingForEmployeeAsync(TenantScope.Create(TenantA), StoreA, Employee);

        Assert.Equal("Təzə qeyd", Assert.Single(rows).Note);
    }

    // ─────────────────── qoşqular ───────────────────

    private static StoreScope Scope(Guid storeId) =>
        StoreScope.SingleStore(TenantScope.Create(TenantA), storeId);

    private static (ShiftHandoffUseCase UseCase, FakeHandoffRepo Repo, RecordingAudit Audit) Build(
        IServerClock? clock = null, ISystemLimits? limits = null)
    {
        var repo = new FakeHandoffRepo();
        var audit = new RecordingAudit();
        var uc = new ShiftHandoffUseCase(
            repo,
            clock ?? new FixedClock(Now, TimeTrustLevel.ServerVerified),
            audit,
            limits);
        return (uc, repo, audit);
    }

    /// <summary>Portun yaddaşdakı ekvivalenti — şərti UPDATE davranışı da daxil olmaqla
    /// (artıq qəbul edilmiş və ya öz qeydi olan sətir <c>false</c> qaytarır).</summary>
    private sealed class FakeHandoffRepo : IShiftHandoffNoteRepository
    {
        public List<ShiftHandoffNote> Rows { get; } = new();

        /// <summary>Oxu ilə yazı arasındakı yarış pəncərəsini modelləşdirmək üçün qarmaq.</summary>
        public Action? OnGet { get; set; }

        public ShiftHandoffNote Seed(Guid tenantId, Guid storeId, Guid authorId, string text, DateTimeOffset createdAt)
        {
            var note = new ShiftHandoffNote(
                noteId: Guid.NewGuid(), tenantId: tenantId, storeId: storeId,
                authorEmployeeId: authorId, note: text,
                workDate: DateOnly.FromDateTime(createdAt.UtcDateTime),
                createdAt: createdAt, maxLength: 1000);
            Rows.Add(note);
            return note;
        }

        public Task<IReadOnlyList<ShiftHandoffNote>> ListOpenForStoreAsync(
            TenantScope tenantScope, Guid storeId, int limit, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            IReadOnlyList<ShiftHandoffNote> result = limit <= 0
                ? Array.Empty<ShiftHandoffNote>()
                : Rows.Where(n => (tenantScope.IsRoot || n.TenantId == tenantScope.TenantId)
                                  && n.StoreId == storeId && !n.IsAcknowledged)
                      .OrderByDescending(n => n.CreatedAt)
                      .Take(limit)
                      .ToList();
            return Task.FromResult(result);
        }

        public Task<ShiftHandoffNote?> GetByIdAsync(
            TenantScope tenantScope, Guid noteId, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            var row = Rows.FirstOrDefault(
                n => n.Id == noteId && (tenantScope.IsRoot || n.TenantId == tenantScope.TenantId));
            // Nüsxə QAYTARILIR ki, yarış qarmağı sətri dəyişəndə use case-in əlindəki obyekt
            // (real adapterdə olduğu kimi) köhnə vəziyyəti daşısın.
            var snapshot = row is null ? null : ShiftHandoffNote.Reconstitute(
                row.Id, row.TenantId, row.StoreId, row.AuthorEmployeeId, row.Note,
                row.WorkDate, row.CreatedAt, row.AcknowledgedBy, row.AcknowledgedAt);
            OnGet?.Invoke();
            return Task.FromResult(snapshot);
        }

        public Task InsertAsync(ShiftHandoffNote note, CancellationToken ct = default)
        {
            Rows.Add(note);
            return Task.CompletedTask;
        }

        public Task<bool> TryAcknowledgeAsync(
            TenantScope tenantScope, Guid noteId, Guid employeeId, DateTimeOffset acknowledgedAt,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            var row = Rows.FirstOrDefault(
                n => n.Id == noteId && (tenantScope.IsRoot || n.TenantId == tenantScope.TenantId));
            if (row is null || row.IsAcknowledged || row.AuthorEmployeeId == employeeId)
                return Task.FromResult(false);
            row.Acknowledge(employeeId, acknowledgedAt);
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();

#pragma warning disable CS0618 // köhnə imza — fake bütün overload-ları eyni siyahıya yazır
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
#pragma warning restore CS0618

        public Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset now, TimeTrustLevel trust) { _now = now; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, _trust));
    }

    /// <summary>Root parametrlərinin sabit dəyərləri — `system_limits` cədvəlinin yerinə.</summary>
    private sealed class FixedLimits : ISystemLimits
    {
        private readonly int _noteMaxChars;
        private readonly int _visibilityHours;
        public FixedLimits(int noteMaxChars, int visibilityHours)
        {
            _noteMaxChars = noteMaxChars;
            _visibilityHours = visibilityHours;
        }

#pragma warning disable CS0618 // köhnə (tenant-siz) imzalar — use case yeni overload-u çağırır
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(GetIntCore(key).ToString(System.Globalization.CultureInfo.InvariantCulture));
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(GetIntCore(key));
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult((decimal)GetIntCore(key));
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(GetIntCore(key) != 0);
#pragma warning restore CS0618

        private int GetIntCore(SystemLimitKey key) => key switch
        {
            SystemLimitKey.ShiftHandoffNoteMaxChars => _noteMaxChars,
            SystemLimitKey.ShiftHandoffVisibilityHours => _visibilityHours,
            _ => 0,
        };
    }
}
