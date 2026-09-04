using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.ShiftHandoff;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using Xunit;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;

namespace KompasOS.Core.Tests;

/// <summary>
/// Kiosk «İşçi Ana Ekranı» kartlarını qidalandıran YENİ portların müqaviləsi.
/// <para>
/// <b>Varlıq səbəbi:</b> bu kartlar əvvəl UYDURMA data göstərirdi. Real mənbəyə keçidin ən
/// təhlükəli səhvi «boş qaytar, susqun keç» olardı — işçi tapşırığı/xalı OLDUĞU halda «yoxdur»
/// görər və son tarixi buraxardı. Aşağıdakı hallar həmin fail-silent qapısını kilidləyir və
/// süzgəc semantikasını (tenant/işçi izolyasiyası, görünmə pəncərəsi) sabitləyir.
/// </para>
/// </summary>
public class KioskHomePortContractTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherEmployee = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid StoreA = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid StoreB = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset Now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    // ───────────────────────────────────────────────────────────────────────
    // FAIL-SILENT QADAĞASI — portu implement etməyən adapter SUSMAMALIDIR.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Tasks_Default_Port_Implementasiyasi_Bos_Siyahi_Yerine_Istisna_Atir()
    {
        // Boş siyahı qaytarılsaydı, tapşırığı olan işçi «tapşırığınız yoxdur» görərdi.
        ITaskRepository stub = new PortlessTaskRepo();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            stub.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee));
    }

    [Fact]
    public async Task Points_Default_Port_Implementasiyasi_Sifir_Yerine_Istisna_Atir()
    {
        // `PointsCardSummary.Empty` qaytarılsaydı, işçi qazandığı xalın itdiyini düşünərdi.
        IPointsEntryRepository stub = new PortlessPointsRepo();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            stub.GetCardSummaryAsync(
                TenantScope.Create(TenantA), Employee,
                new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1)));
    }

    [Fact]
    public async Task Default_Implementasiyanin_Mesajinda_Adapterin_Adi_Var()
    {
        // Diaqnoz üçün: hansı adapterin portu implement etmədiyi log-da və UI status
        // sətrində dərhal görünməlidir.
        ITaskRepository stub = new PortlessTaskRepo();

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() =>
            stub.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee));

        Assert.Contains(nameof(PortlessTaskRepo), ex.Message, StringComparison.Ordinal);
    }

    // ───────────────────────────────────────────────────────────────────────
    // TAPŞIRIQLAR — tenant/işçi izolyasiyası, «bağlanmamış» semantikası.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Tasks_Basqa_Iscinin_Tapsirigi_Sizmir()
    {
        var repo = new FakeTaskRepo();
        repo.Add(NewTask(TenantA, OtherEmployee, "Anbar sayımı"));

        var rows = await repo.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Tasks_Basqa_Tenantin_Setri_Sizmir()
    {
        // Eyni employeeId-nin başqa tenant-də sətri olması nəzəri haldır, lakin tenant
        // süzgəci pozulsaydı məhz belə görünərdi — ona görə test bilərəkdən eyni ID işlədir.
        var repo = new FakeTaskRepo();
        repo.Add(NewTask(TenantB, Employee, "Yad tenant tapşırığı"));

        var rows = await repo.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Tasks_Bos_Netice_Istisna_Atmir()
    {
        // Sətir yoxdursa bu, NORMAL haldır: kart «açıq tapşırığınız yoxdur» göstərir.
        // Boş nəticə ilə «port yoxdur» halı bir-birindən AYRILMALIDIR.
        var repo = new FakeTaskRepo();

        var rows = await repo.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Tasks_Tesdiq_Gozleyen_Setir_Siyahida_QALIR()
    {
        // `EVIDENCE_SUBMITTED` «bitdi» demək deyil — rədd edilə bilər. Siyahıdan çıxarmaq
        // işçini yenidən göndərmə ehtiyacından xəbərsiz qoyardı (öz-düzəliş sorğusu da
        // məhz bu statusda yaşayır).
        var repo = new FakeTaskRepo();
        var task = NewTask(TenantA, Employee, "Vitrin yenilənməsi");
        task.SubmitEvidence(new[] { "https://example/e1.jpg" }, Now);
        repo.Add(task);

        var rows = await repo.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee);

        var only = Assert.Single(rows);
        Assert.Equal(TaskStatus.EvidenceSubmitted, only.Status);
    }

    [Fact]
    public async Task Tasks_Baglanmis_Setir_Siyahida_YOXDUR()
    {
        var repo = new FakeTaskRepo();
        var task = NewTask(TenantA, Employee, "Müştəri geri-zəngi");
        task.Cancel(OtherEmployee, Now);
        repo.Add(task);

        Assert.Empty(await repo.ListOpenForAssigneeAsync(TenantScope.Create(TenantA), Employee));
    }

    [Fact]
    public void Tasks_Reconstitute_Yaratma_Yoxlamalarina_Ilismir()
    {
        // Köhnə/kənar yazıcının qoyduğu 200 simvoldan uzun başlıq və ya `deadline <= created_at`
        // BİR sətir bütün kartı çökdürməməlidir — bunlar yazmanın, oxunun qüsuru deyil.
        var longTitle = new string('x', TaskItem.MaxTitleLength + 50);

        var task = TaskItem.Reconstitute(
            taskId: Guid.NewGuid(), tenantId: TenantA, title: longTitle, description: "",
            assigneeId: Employee, assignedBy: OtherEmployee,
            deadline: Now, createdAt: Now,
            priority: TaskPriority.Normal, storeId: StoreA, requiresEvidence: true,
            source: TaskSource.Assigned, status: TaskStatus.Overdue,
            evidenceUrls: null, submittedAt: null, reviewedBy: null, reviewedAt: null,
            rejectionReason: null, completedAt: null, cancelledAt: null, escalatedAt: Now);

        Assert.Equal(longTitle, task.Title);
        Assert.Equal(TaskStatus.Overdue, task.Status);
        // Bərpa YENİ tapşırıq deyil — heç bir hadisə yayılmır.
        Assert.Empty(task.CollectEvents());
    }

    // ───────────────────────────────────────────────────────────────────────
    // XALLAR — «növbəti mükafata qalan» düsturu və dövr sərhədləri.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void Points_Novbeti_Mukafata_Qalan_Fərqdir()
    {
        var summary = new PointsCardSummary(AvailablePoints: 1240, MonthlyDelta: 180, NextRewardCost: 2000);

        Assert.Equal(760, summary.ToNextReward);
    }

    [Fact]
    public void Points_Hedef_Artiq_Tutulubsa_Qalan_Sifirdir_Menfi_DEYIL()
    {
        // Hamısı əlçatandırsa port ən BAHALI mükafatı qaytarır — ölçən 100% dolu görünsün.
        var summary = new PointsCardSummary(AvailablePoints: 5000, MonthlyDelta: 0, NextRewardCost: 2000);

        Assert.Equal(0, summary.ToNextReward);
    }

    [Fact]
    public void Points_Kataloq_Bosdursa_Hedef_YOXDUR()
    {
        // `null` ilə `0` FƏRQLİ hallardır: birincisi «hədəf yoxdur», ikincisi «hədəfə çatdın».
        // Kart bunları ayırd edib «Növbəti mükafat: 0» yazmamalıdır.
        var summary = new PointsCardSummary(AvailablePoints: 300, MonthlyDelta: 40, NextRewardCost: null);

        Assert.Null(summary.NextRewardCost);
        Assert.Equal(0, summary.ToNextReward);
    }

    [Theory]
    // Yarı-açıq aralıq: 30 iyun birinci dövrə, 1 iyul ikinciyə düşür — heç bir gün İKİ dövrdə deyil.
    [InlineData(2026, 1, 1, 2026, 1, 1, 2026, 7, 1)]
    [InlineData(2026, 6, 30, 2026, 1, 1, 2026, 7, 1)]
    [InlineData(2026, 7, 1, 2026, 7, 1, 2027, 1, 1)]
    [InlineData(2026, 12, 31, 2026, 7, 1, 2027, 1, 1)]
    public void Points_Dovru_1_Yanvar_Ve_1_Iyulda_Sifirlanir(
        int y, int m, int d, int sy, int sm, int sd, int ey, int em, int ed)
    {
        var period = PointsPeriod.Containing(new DateOnly(y, m, d));

        Assert.Equal(new DateOnly(sy, sm, sd), period.Start);
        Assert.Equal(new DateOnly(ey, em, ed), period.End);
        Assert.True(period.Contains(new DateOnly(y, m, d)));
        // Sıfırlanma günü ARTIQ növbəti dövrə aiddir.
        Assert.False(period.Contains(period.End));
    }

    // ───────────────────────────────────────────────────────────────────────
    // NÖVBƏ TƏHVİLİ QEYDLƏRİ — mağaza izolyasiyası + görünmə pəncərəsi sərhədləri.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Handoff_Basqa_Magazanin_Qeydi_Sizmir()
    {
        var repo = new FakeHandoffRepo();
        repo.Add(NewNote(TenantA, StoreB, OtherEmployee, "Kassada 200 ₼ artıq qalıb", Now));

        var rows = await repo.ListOpenForStoreAsync(TenantScope.Create(TenantA), StoreA, 50);

        Assert.Empty(rows);
    }

    [Fact]
    public async Task Handoff_Basqa_Tenantin_Qeydi_Sizmir()
    {
        var repo = new FakeHandoffRepo();
        repo.Add(NewNote(TenantB, StoreA, OtherEmployee, "Yad tenant qeydi", Now));

        Assert.Empty(await repo.ListOpenForStoreAsync(TenantScope.Create(TenantA), StoreA, 50));
    }

    [Fact]
    public async Task Handoff_Qebul_Edilmis_Qeyd_Qaytarilmir()
    {
        var repo = new FakeHandoffRepo();
        var note = NewNote(TenantA, StoreA, OtherEmployee, "Anbarda 3 karton yerini dəyiş", Now.AddHours(-1));
        note.Acknowledge(Employee, Now);
        repo.Add(note);

        Assert.Empty(await repo.ListOpenForStoreAsync(TenantScope.Create(TenantA), StoreA, 50));
    }

    [Fact]
    public async Task Handoff_Sifir_Limit_Bos_Qaytarir()
    {
        var repo = new FakeHandoffRepo();
        repo.Add(NewNote(TenantA, StoreA, OtherEmployee, "Qeyd", Now));

        Assert.Empty(await repo.ListOpenForStoreAsync(TenantScope.Create(TenantA), StoreA, 0));
    }

    [Theory]
    [InlineData(0, true)]     // indicə yazılıb
    [InlineData(11.9, true)]  // pəncərə hələ açıq
    [InlineData(12, true)]    // DƏQİQ sərhəd — daxildir (`<=`)
    [InlineData(12.1, false)] // sərhəddən sonra
    public void Handoff_Gorunme_Penceresinin_Serhedi(double ageHours, bool visible)
    {
        // 12 saat — `SHIFT_HANDOFF_VISIBILITY_HOURS` defolt dəyəri. Sərhəd DAXİLİDİR:
        // tam 12 saat əvvəlki qeydi gizlətmək növbəti işçini xəbərdarlıqsız qoyardı.
        var note = NewNote(TenantA, StoreA, OtherEmployee, "Kassa qeydi", Now.AddHours(-ageHours));

        Assert.Equal(visible, note.IsVisibleAt(Now, visibilityHours: 12));
    }

    [Fact]
    public void Handoff_Gelecek_Tarixli_Qeyd_Gorunmur()
    {
        // Mənfi yaş = saat sürüşməsi və ya yanlış yazma. «0 saat əvvəl» kimi göstərmək
        // qeydin real vaxtını gizlədərdi.
        var note = NewNote(TenantA, StoreA, OtherEmployee, "Gələcək qeyd", Now.AddHours(1));

        Assert.False(note.IsVisibleAt(Now, visibilityHours: 12));
    }

    [Fact]
    public void Handoff_Reconstitute_Root_Heddini_Yeniden_Yoxlamir()
    {
        // `SHIFT_HANDOFF_NOTE_MAX_CHARS` AZALDILA bilər. Bərpa onu tətbiq etsəydi, bir
        // konfiqurasiya dəyişikliyi ARTIQ yazılmış qeydləri oxunmaz edərdi.
        var longNote = new string('x', 5000);

        var note = ShiftHandoffNote.Reconstitute(
            noteId: Guid.NewGuid(), tenantId: TenantA, storeId: StoreA,
            authorEmployeeId: OtherEmployee, note: longNote,
            workDate: new DateOnly(2026, 8, 30), createdAt: Now,
            acknowledgedBy: null, acknowledgedAt: null);

        Assert.Equal(longNote, note.Note);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Köməkçilər
    // ───────────────────────────────────────────────────────────────────────

    private static TaskItem NewTask(Guid tenantId, Guid assigneeId, string title) =>
        new(taskId: Guid.NewGuid(), tenantId: tenantId, title: title,
            assigneeId: assigneeId, assignedBy: Guid.Parse("77777777-7777-7777-7777-777777777777"),
            deadline: Now.AddDays(2), createdAt: Now.AddDays(-1), storeId: StoreA);

    private static ShiftHandoffNote NewNote(
        Guid tenantId, Guid storeId, Guid authorId, string text, DateTimeOffset createdAt) =>
        new(noteId: Guid.NewGuid(), tenantId: tenantId, storeId: storeId,
            authorEmployeeId: authorId, note: text,
            workDate: DateOnly.FromDateTime(createdAt.UtcDateTime),
            createdAt: createdAt, maxLength: 1000);

    /// <summary>Yalnız köhnə metodları implement edən adapter — default interfeys
    /// implementasiyasının davranışını yoxlamaq üçün.</summary>
    private sealed class PortlessTaskRepo : ITaskRepository
    {
        public Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default)
            => Task.FromResult<TaskItem?>(null);
        public Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(
            Guid tenantId, DateTimeOffset now, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TaskItem>>(Array.Empty<TaskItem>());
        public Task SaveAsync(TaskItem task, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class PortlessPointsRepo : IPointsEntryRepository
    {
        public Task<PointsEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default)
            => Task.FromResult<PointsEntry?>(null);
        public Task SaveAsync(PointsEntry entry, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Adapterin SQL süzgəclərinin yaddaş güzgüsü — port MÜQAVİLƏSİNİ (kimin sətri
    /// görünür) test edir. Sorğunun ÖZÜ ayrıca kilidlənir
    /// (<c>KompasOS.Infrastructure.Tests.KioskHomeRepositorySqlShapeTests</c>).</summary>
    private sealed class FakeTaskRepo : ITaskRepository
    {
        private readonly List<TaskItem> _rows = new();
        public void Add(TaskItem t) => _rows.Add(t);

        public Task<IReadOnlyList<TaskItem>> ListOpenForAssigneeAsync(
            TenantScope tenantScope, Guid assigneeId, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            IReadOnlyList<TaskItem> result = _rows
                .Where(t => tenantScope.IsRoot || t.TenantId == tenantScope.TenantId)
                .Where(t => t.AssigneeId == assigneeId)
                .Where(t => t.Status.IsOutstanding())
                .OrderBy(t => t.Deadline)
                .ToList();
            return Task.FromResult(result);
        }

        public Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default)
            => Task.FromResult(_rows.FirstOrDefault(t => t.TenantId == tenantId && t.Id == taskId));
        public Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(
            Guid tenantId, DateTimeOffset now, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TaskItem>>(Array.Empty<TaskItem>());
        public Task SaveAsync(TaskItem task, CancellationToken ct = default) { _rows.Add(task); return Task.CompletedTask; }
    }

    private sealed class FakeHandoffRepo : IShiftHandoffNoteRepository
    {
        private readonly List<ShiftHandoffNote> _rows = new();
        public void Add(ShiftHandoffNote n) => _rows.Add(n);

        public Task<IReadOnlyList<ShiftHandoffNote>> ListOpenForStoreAsync(
            TenantScope tenantScope, Guid storeId, int limit, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            if (limit <= 0) return Task.FromResult<IReadOnlyList<ShiftHandoffNote>>(Array.Empty<ShiftHandoffNote>());
            IReadOnlyList<ShiftHandoffNote> result = _rows
                .Where(n => tenantScope.IsRoot || n.TenantId == tenantScope.TenantId)
                .Where(n => n.StoreId == storeId)
                .Where(n => !n.IsAcknowledged)
                .OrderByDescending(n => n.CreatedAt)
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }

        // Yazma yolu bu test faylının mövzusu DEYİL (burada oxu portunun forması yoxlanılır);
        // davranışı `ShiftHandoffUseCaseTests`-dədir.
        public Task<ShiftHandoffNote?> GetByIdAsync(
            TenantScope tenantScope, Guid noteId, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            return Task.FromResult(_rows.FirstOrDefault(
                n => n.Id == noteId && (tenantScope.IsRoot || n.TenantId == tenantScope.TenantId)));
        }

        public Task InsertAsync(ShiftHandoffNote note, CancellationToken ct = default)
        {
            _rows.Add(note);
            return Task.CompletedTask;
        }

        public Task<bool> TryAcknowledgeAsync(
            TenantScope tenantScope, Guid noteId, Guid employeeId, DateTimeOffset acknowledgedAt,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(tenantScope);
            var row = _rows.FirstOrDefault(
                n => n.Id == noteId && (tenantScope.IsRoot || n.TenantId == tenantScope.TenantId));
            if (row is null || row.IsAcknowledged || row.AuthorEmployeeId == employeeId)
                return Task.FromResult(false);
            if (!row.IsAcknowledged) row.Acknowledge(employeeId, acknowledgedAt);
            return Task.FromResult(true);
        }
    }
}
