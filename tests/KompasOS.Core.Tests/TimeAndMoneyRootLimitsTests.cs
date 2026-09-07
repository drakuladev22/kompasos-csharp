#pragma warning disable CS0618 // köhnə (tenant-siz) port imzaları — saxtalar onları implement edir
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Application.SalesPoints;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.Core.Tests;

/// <summary>
/// «VAXT VƏ PUL» paketi — Y-22, Y-23, Y-29, Y-30, Y-32, Y-33.
///
/// <para>
/// Bu altı tapıntının ortaq cəhəti var: hər biri İKİ MƏNBƏ probleminin bir formasıdır —
/// ya kod DB/Python etalonundan fərqli düstur işlədir (Y-22), ya eyni qayda üçün iki fərqli
/// hədd oxunur (Y-23), ya da sahibkarın təyin etdiyi Root parametri heç yerdə oxunmur
/// (Y-29, Y-32, Y-33). Nəticə hər halda eynidir: <b>istifadəçinin cibinə dəyən səhv rəqəm</b>.
/// </para>
///
/// <para>
/// Testlər QƏSDƏN «parametri dəyiş → nəticənin dəyişdiyini gör» formasındadır: sabit dəyəri
/// təkrar yazan test parametrin qoşulu olub-olmadığını AYIRD EDƏ BİLMİR.
/// </para>
/// </summary>
public class TimeAndMoneyRootLimitsTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-1111111111aa");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-2222222222aa");
    private static readonly Guid Store = new("33333333-3333-3333-3333-3333333333aa");
    private static readonly Guid Op = new("44444444-4444-4444-4444-4444444444aa");
    private static readonly Guid Actor = new("55555555-5555-5555-5555-5555555555aa");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 15, 0, 0, TimeSpan.Zero);

    private static StoreScope Scope() => StoreScope.SingleStore(TenantScope.Create(Tenant), Store);

    // ═══════════════════════════════════════════════════════════════════════
    // Y-22 — CƏRİMƏ DÜSTURU DB TRIGGER-İ İLƏ EYNİDİR (30 saniyəlik güzəşt YOXDUR)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Sərhəd halları: DB-dəki <c>calculate_leave_penalty()</c> və Python
    /// <c>penalty.py</c> düsturu <c>CEIL(saniyə / 60)</c>-dır. Güzəşt olsaydı 1–30 saniyə
    /// «0 dəqiqə» sayılardı və eyni qayıdış üçün iki fərqli məbləğ yaranardı.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]      // dəqiq vaxtında
    [InlineData(1, 1)]      // 1 saniyə → 1 dəqiqə (CEIL)
    [InlineData(29, 1)]     // güzəşt olsaydı: 0
    [InlineData(30, 1)]     // güzəşt olsaydı: 0  ← raportdakı ssenari
    [InlineData(31, 1)]     // güzəşt olsaydı: 1 (təsadüfən uyğun gəlirdi)
    [InlineData(59, 1)]
    [InlineData(60, 1)]     // tam bir dəqiqə
    [InlineData(61, 2)]
    [InlineData(90, 2)]
    public void Y22_Elapsed_Minutes_Follow_Plain_Ceiling(int seconds, int expectedElapsed)
    {
        var p = LeavePenalty.Calculate(T0, T0.AddSeconds(seconds), allowanceMinutes: 0);
        Assert.Equal(expectedElapsed, p.ElapsedMinutes);
    }

    /// <summary>
    /// Raportdakı konkret hesab: allowance 60, sorğu 15:00:00, qayıdış 16:00:30.
    /// Python/DB → elapsed 61, delay 1, total 62. Güzəştli kod 60 verirdi.
    /// </summary>
    [Fact]
    public void Y22_Reported_Scenario_Matches_Python_And_Db_Trigger()
    {
        var p = LeavePenalty.Calculate(T0, T0.AddMinutes(60).AddSeconds(30), allowanceMinutes: 60);

        Assert.Equal(61, p.ElapsedMinutes);
        Assert.Equal(1, p.DelayMinutes);
        Assert.Equal(62, p.TotalMinutes);   // allowance + 2 × delay
        Assert.True(p.IsLate);
    }

    /// <summary>
    /// Geniş aralıqda DB trigger düsturu ilə tam uyğunluq — gələcəkdə hər hansı
    /// «tolerantlıq» sabiti əlavə edilsə bu test dərhal sınır.
    /// </summary>
    [Fact]
    public void Y22_Matches_Db_Trigger_Formula_Across_Range()
    {
        for (var seconds = 0; seconds <= 600; seconds++)
        {
            var expected = (int)Math.Ceiling(seconds / 60d);
            var actual = LeavePenalty.Calculate(T0, T0.AddSeconds(seconds), allowanceMinutes: 0).ElapsedMinutes;
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>Düstur invariantı: <c>total = allowance + 2 × max(0, elapsed − allowance)</c>.</summary>
    [Fact]
    public void Y22_Early_Return_Never_Creates_Bonus()
    {
        var p = LeavePenalty.Calculate(T0, T0.AddMinutes(45), allowanceMinutes: 60);

        Assert.Equal(0, p.DelayMinutes);      // mənfi gecikmə YOXDUR
        Assert.Equal(60, p.TotalMinutes);     // erkən qayıdış «bonus» qazandırmır
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Y-23 — CÜT-NƏZARƏT HƏDDİ HƏR İKİ YOLDA EYNİDİR
    // ═══════════════════════════════════════════════════════════════════════

    [Fact]
    public void Y23_Explicit_Time_Path_Uses_The_Given_Threshold_Not_The_Constant()
    {
        // Root həddi 10 dəqiqəyə endirib. 12 dəqiqəlik açıq vaxt İKİNCİ TƏSDİQ tələb edir —
        // əvvəl bu yol sabit 30-la müqayisə edirdi və 12 dəqiqəni DƏRHAL qüvvəyə mindirirdi.
        var req = Pending();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            req.VerifyReturn(Op, T0.AddMinutes(60), T0.AddMinutes(48), dualControlThresholdMinutes: 10));

        Assert.Contains("cüt nəzarət", ex.Message);
        Assert.Equal(LeaveStatus.PendingReturnVerification, req.Status);   // mutasiya YOXDUR
    }

    [Fact]
    public void Y23_Below_Threshold_Explicit_Time_Still_Passes()
    {
        var req = Pending();

        var penalty = req.VerifyReturn(Op, T0.AddMinutes(60), T0.AddMinutes(52), dualControlThresholdMinutes: 10);

        Assert.Equal(LeaveStatus.Verified, req.Status);
        Assert.Equal(52, penalty.ElapsedMinutes);
    }

    /// <summary>
    /// İKİ YOLUN PARİTETİ — eyni delta, eyni hədd, eyni qərar. Bu, Y-23-ün özəyidir:
    /// «Vaxtı Əllə Təyin Et» ikinci təsdiq tələb edirsə, təsdiq ekranındakı qısayol da
    /// həmin deltanı dərhal qüvvəyə mindirməməlidir.
    /// </summary>
    [Theory]
    [InlineData(10, 12, true)]    // hədd 10, delta 12 → hər iki yol dual-control
    [InlineData(10, 8, false)]    // hədd 10, delta 8  → hər iki yol sərbəst
    [InlineData(45, 40, false)]   // hədd 45 (Root artırıb), delta 40 → sərbəst
    [InlineData(45, 50, true)]
    public void Y23_Both_Paths_Agree_On_The_Same_Threshold(int threshold, int deltaMinutes, bool expectsDualControl)
    {
        var systemTime = T0.AddMinutes(120);
        var overriddenTime = systemTime.AddMinutes(-deltaMinutes);

        // Yol A — «Vaxtı Əllə Təyin Et»
        var a = Pending();
        var over = a.ApplyManualOverride(Op, overriddenTime, systemTime, "kifayət qədər uzun səbəb", threshold);
        Assert.Equal(expectsDualControl, over.RequiresDualControl);

        // Yol B — təsdiq ekranındakı açıq-vaxt qısayolu
        var b = Pending();
        if (expectsDualControl)
        {
            Assert.Throws<InvalidOperationException>(() =>
                b.VerifyReturn(Op, systemTime, overriddenTime, threshold));
        }
        else
        {
            b.VerifyReturn(Op, systemTime, overriddenTime, threshold);
            Assert.Equal(LeaveStatus.Verified, b.Status);
        }
    }

    /// <summary>Qüsurlu (≤0) tenant dəyəri SPEC defoltuna düşür — vaxt düzəlişi yolu
    /// bir konfiqurasiya sətri ucbatından tamamilə bağlanmır.</summary>
    [Theory]
    [InlineData(0, 30)]
    [InlineData(-5, 30)]
    [InlineData(10, 10)]
    public void Y23_Invalid_Threshold_Falls_Back_To_Spec_Default(int raw, int expected) =>
        Assert.Equal(expected, LeaveRequestAggregate.NormalizeDualControlThreshold(raw));

    [Fact]
    public async Task Y23_UseCase_Feeds_The_Tenant_Threshold_Into_The_Verify_Path()
    {
        // Root DUAL_CONTROL_THRESHOLD_MINUTES = 10. 12 dəqiqəlik açıq vaxt rədd olunmalıdır.
        var limits = new TunableSystemLimits().Set(SystemLimitKey.DualControlThresholdMinutes, 10);
        var (uc, fines, leaves) = MakeLeaveUc(limits, new[] { T0, T0.AddMinutes(60), T0.AddMinutes(60) });

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(30));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(
            Scope(), Store, Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(48));   // delta = 60 − 48 = 12 dəq

        Assert.Equal(LeaveVerificationOutcome.InvalidState, r.Outcome);
        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request.Id].Status);
        Assert.Empty(fines.Saved);   // cərimə azaldılmadı, ümumiyyətlə yaradılmadı
    }

    [Fact]
    public async Task Y23_UseCase_Default_Threshold_Still_Allows_A_Small_Correction()
    {
        // Nəzarət testi: eyni 12 dəqiqə, hədd 30 (defolt) → keçir. Yəni yuxarıdakı rədd
        // həddin OXUNMASINDAN gəlir, sadəcə «açıq vaxt bağlandı»dan yox.
        var limits = new TunableSystemLimits();   // DefaultLimits → 30
        var (uc, _, leaves) = MakeLeaveUc(limits, new[] { T0, T0.AddMinutes(60), T0.AddMinutes(60) });

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(30));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(
            Scope(), Store, Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(48));

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Equal(LeaveStatus.Verified, leaves.All[opened.Request.Id].Status);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Y-29 — ETİRAZ PƏNCƏRƏSİ NƏŞR ANINDA TENANT PARAMETRİNDƏN GƏLİR
    // ═══════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(48)]
    [InlineData(120)]
    public async Task Y29_Publish_Uses_Tenant_Appeal_Window(int hours)
    {
        var limits = new TunableSystemLimits().Set(SystemLimitKey.FineAppealWindowHours, hours);
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var clock = new FixedClock(T0);
        var uc = MakeFineReviewUc(repo, limits, clock);

        var published = await uc.ApproveAsync(Scope(), Tenant, Actor, fine.Id);

        Assert.Equal(hours, published.AppealWindowHours);
        Assert.Equal(T0.AddHours(hours), published.AppealWindowClosesAt);
    }

    [Fact]
    public async Task Y29_Corrupt_Appeal_Window_Falls_Back_To_72()
    {
        // Sıfır pəncərə işçinin etiraz hüququnu TAMAMİLƏ silərdi — fallback fail-safe-dir.
        var limits = new TunableSystemLimits().Set(SystemLimitKey.FineAppealWindowHours, 0);
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var uc = MakeFineReviewUc(repo, limits, new FixedClock(T0));

        var published = await uc.ApproveAsync(Scope(), Tenant, Actor, fine.Id);

        Assert.Equal(Fine.DefaultAppealWindowHours, published.AppealWindowHours);
        Assert.Equal(T0.AddHours(72), published.AppealWindowClosesAt);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Y-30 — SÜBUTSUZ / AÇILA BİLMƏYƏN CƏRİMƏ NƏŞR EDİLMİR
    // ═══════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Y30_Manual_Fine_With_Unsynced_Evidence_Is_Held_Not_Published()
    {
        var repo = RepoWithPendingFine(FineSource.ManualCamera, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0),
            evidenceSync: new StubEvidenceSync(fine.Id));

        var result = await uc.PublishBatchAsync(Scope(), Tenant, Actor, "2026-03", new[] { fine.Id });

        Assert.Empty(result.Published);
        Assert.Equal(new[] { fine.Id }, result.HeldMissingEvidence);
        Assert.True(result.HasHeldRows);
        // Sətir mutasiya OLUNMUR — növbəti icmalda yenidən görünür (rədd deyil, təxirə salma).
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Y30_Auto_Delay_Fine_Is_Never_Held_For_Missing_Photo()
    {
        // AUTO_DELAY cəriməsinin şəkli YOXDUR və olmamalıdır — onları saxlasaydıq gecikmə
        // cərimələrinin HAMISI əbədi «gözləyən» qalardı.
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0),
            evidenceSync: new StubEvidenceSync(fine.Id));

        var result = await uc.PublishBatchAsync(Scope(), Tenant, Actor, "2026-03", new[] { fine.Id });

        Assert.Equal(new[] { fine.Id }, result.Published);
        Assert.Empty(result.HeldMissingEvidence);
    }

    [Fact]
    public async Task Y30_Inactive_Employee_Fine_Is_Held()
    {
        // Etiraz pəncərəsi `published_at`-dan başlayır, deaktiv hesab isə giriş edə bilmir →
        // açıla bilməyən pəncərəli cərimə struktur olaraq natamamdır.
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0),
            employees: new StubEmployeeStatus(activeEmployees: Array.Empty<Guid>()));

        var result = await uc.PublishBatchAsync(Scope(), Tenant, Actor, "2026-03", new[] { fine.Id });

        Assert.Equal(new[] { fine.Id }, result.HeldInactiveEmployee);
        Assert.Empty(result.Published);
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Y30_Single_Row_Approve_Refuses_Unsynced_Evidence()
    {
        // Tək-sətir yolunda sükutla «heç nə etmədim» qaytarmaq olmaz — operator cərimənin
        // nəşr olunduğunu düşünərdi.
        var repo = RepoWithPendingFine(FineSource.ManualCamera, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0),
            evidenceSync: new StubEvidenceSync(fine.Id));

        var ex = await Assert.ThrowsAsync<FinePublishHeldException>(() =>
            uc.ApproveAsync(Scope(), Tenant, Actor, fine.Id));

        Assert.Equal(FinePublishHoldReason.UnsyncedEvidence, ex.Reason);
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    [Fact]
    public async Task Y30_Batch_Partitions_Keep_And_Discard_Under_One_Batch_Id()
    {
        var repo = new InMemoryFineRepo();
        var keep = MakePendingFine(FineSource.AutoDelay);
        var drop = MakePendingFine(FineSource.AutoDelay);
        repo.Saved[keep.Id] = keep;
        repo.Saved[drop.Id] = drop;
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0));

        var result = await uc.PublishBatchAsync(
            Scope(), Tenant, Actor, "2026-03",
            new[] { keep.Id, drop.Id },
            new[] { FineDecision.Discard(drop.Id, "səhvən yazılmış cərimə") });

        Assert.Equal(new[] { keep.Id }, result.Published);
        Assert.Equal(new[] { drop.Id }, result.Discarded);
        Assert.Equal(2, result.Total);
        Assert.Equal(FineStatus.Published, repo.Saved[keep.Id].Status);
        Assert.Equal(FineStatus.Reversed, repo.Saved[drop.Id].Status);
        // Hər iki sətir EYNİ partiyaya bağlanır — «bu cərimə hansı icmalda həll olundu?»
        Assert.Equal(result.BatchId, repo.Saved[keep.Id].ReviewBatchId);
        Assert.Equal(result.BatchId, repo.Saved[drop.Id].ReviewBatchId);
    }

    [Fact]
    public async Task Y30_Batch_Applies_One_Appeal_Window_To_Every_Row()
    {
        var limits = new TunableSystemLimits().Set(SystemLimitKey.FineAppealWindowHours, 48);
        var repo = new InMemoryFineRepo();
        var a = MakePendingFine(FineSource.AutoDelay);
        var b = MakePendingFine(FineSource.AutoDelay);
        repo.Saved[a.Id] = a; repo.Saved[b.Id] = b;
        var uc = MakeFineReviewUc(repo, limits, new FixedClock(T0));

        var result = await uc.PublishBatchAsync(Scope(), Tenant, Actor, "2026-03", new[] { a.Id, b.Id });

        Assert.Equal(48, result.AppealWindowHours);
        Assert.All(new[] { a, b }, f => Assert.Equal(T0.AddHours(48), f.AppealWindowClosesAt));
    }

    [Theory]
    [InlineData("2026-3")]
    [InlineData("03-2026")]
    [InlineData("2026-13")]
    [InlineData("")]
    public async Task Y30_Batch_Rejects_Malformed_Review_Month(string month)
    {
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0));

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            uc.PublishBatchAsync(Scope(), Tenant, Actor, month, new[] { fine.Id }));
    }

    [Fact]
    public async Task Y30_Batch_Without_Permission_Mutates_Nothing()
    {
        var repo = RepoWithPendingFine(FineSource.AutoDelay, out var fine);
        var uc = MakeFineReviewUc(repo, new TunableSystemLimits(), new FixedClock(T0),
            permissions: TestPermissions.DenyAll());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.PublishBatchAsync(Scope(), Tenant, Actor, "2026-03", new[] { fine.Id }));
        Assert.Equal(FineStatus.PendingReview, repo.Saved[fine.Id].Status);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Y-32 — XAL ETİRAZ PƏNCƏRƏSİ ROOT PARAMETRİNDƏNDİR
    // ═══════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(48)]
    [InlineData(96)]
    public async Task Y32_Award_Freezes_The_Tenant_Dispute_Window(int hours)
    {
        var limits = new TunableSystemLimits().Set(SystemLimitKey.SalesPointsDisputeWindowHours, hours);
        var (uc, _) = MakePointsUc(limits);

        var result = await uc.AwardAsync(Scope(), Tenant, Emp, Store, points: 15);

        Assert.Equal(PointsOutcome.Ok, result.Outcome);
        Assert.Equal(hours, result.Entry!.DisputeWindowHours);
        Assert.Equal(T0.AddHours(hours), result.Entry.DisputeWindowClosesAt);
    }

    [Fact]
    public async Task Y32_Shortened_Window_Actually_Closes_The_Dispute_Path()
    {
        // Pəncərənin sadəcə sahədə yazılması kifayət deyil — o, ETİRAZ QAPISINI idarə etməlidir.
        var limits = new TunableSystemLimits().Set(SystemLimitKey.SalesPointsDisputeWindowHours, 48);
        var clock = new MutableClock(T0);
        var (uc, repo) = MakePointsUc(limits, clock);

        var awarded = await uc.AwardAsync(Scope(), Tenant, Emp, Store, points: 15);
        Assert.Equal(48, awarded.Entry!.DisputeWindowHours);

        clock.Now = T0.AddHours(50);            // 48-dən sonra, 72-dən əvvəl
        var disputed = await uc.OpenDisputeAsync(Scope(), Tenant, awarded.Entry.Id, "səbəb ən azı on simvol");

        Assert.Equal(PointsOutcome.InvalidState, disputed.Outcome);
        Assert.Null(repo.All[awarded.Entry.Id].AppealStatus);
    }

    [Fact]
    public async Task Y32_Corrupt_Window_Falls_Back_To_72()
    {
        var limits = new TunableSystemLimits().Set(SystemLimitKey.SalesPointsDisputeWindowHours, 0);
        var (uc, _) = MakePointsUc(limits);

        var result = await uc.AwardAsync(Scope(), Tenant, Emp, Store, points: 15);

        Assert.Equal(PointsEntry.DefaultDisputeWindowHours, result.Entry!.DisputeWindowHours);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Y-33 — OVERTIME NORMALARI ROOT PARAMETRİDİR
    // ═══════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Y33_Daily_Norm_Comes_From_Root_Not_From_A_Class_Constant()
    {
        // Qısaldılmış iş günü: Root gündəlik normanı 7 saata endirir. 8 saat işləyən işçidə
        // 1 saat aşım GÖRÜNMƏLİDİR — əvvəl kod 8-dən sayırdı və aşım sükutla itirdi.
        var limits = new TunableSystemLimits().Set(SystemLimitKey.OvertimeDailyNormHours, 7m);
        var (uc, _, _) = MakeOvertimeUc(limits, workedHours: 8m);

        var report = await uc.RecordForDayAsync(Tenant, Store, WorkDay);

        var record = Assert.Single(report.Records);
        Assert.Equal(7m, record.NormHours);
        Assert.Equal(1m, record.HoursOverNorm);
    }

    [Fact]
    public async Task Y33_Default_Daily_Norm_Still_Eight_Hours()
    {
        // Nəzarət testi: parametr toxunulmayanda davranış DƏYİŞMİR (DefaultLimits = 8.00).
        var (uc, _, _) = MakeOvertimeUc(new TunableSystemLimits(), workedHours: 8m);

        var report = await uc.RecordForDayAsync(Tenant, Store, WorkDay);

        Assert.Equal(0m, Assert.Single(report.Records).HoursOverNorm);
    }

    [Fact]
    public async Task Y33_Weekly_Norm_Comes_From_Root()
    {
        // Həftəlik norma 35 saat: tək gündə 8 saat işləyən işçidə həftəlik pay yaranmır,
        // amma dəyərin OXUNDUĞU hesabatda görünür.
        var limits = new TunableSystemLimits().Set(SystemLimitKey.OvertimeWeeklyNormHours, 35m);
        var (uc, _, _) = MakeOvertimeUc(limits, workedHours: 8m);

        var report = await uc.RecordForDayAsync(Tenant, Store, WorkDay);

        Assert.Equal(35m, report.WeeklyNormHours);
    }

    [Fact]
    public async Task Y33_Notify_Threshold_Comes_From_Root()
    {
        // Aşım 1 saat. Hədd 3 → bildiriş YOX; hədd 1 → bildiriş VAR.
        var high = new TunableSystemLimits()
            .Set(SystemLimitKey.OvertimeDailyNormHours, 7m)
            .Set(SystemLimitKey.OvertimeNotifyThresholdHours, 3m);
        var (ucHigh, _, notifierHigh) = MakeOvertimeUc(high, workedHours: 8m);
        var reportHigh = await ucHigh.RecordForDayAsync(Tenant, Store, WorkDay);
        Assert.False(reportHigh.Notified);
        Assert.False(notifierHigh.Called);

        var low = new TunableSystemLimits()
            .Set(SystemLimitKey.OvertimeDailyNormHours, 7m)
            .Set(SystemLimitKey.OvertimeNotifyThresholdHours, 1m);
        var (ucLow, _, notifierLow) = MakeOvertimeUc(low, workedHours: 8m);
        var reportLow = await ucLow.RecordForDayAsync(Tenant, Store, WorkDay);
        Assert.True(reportLow.Notified);
        Assert.True(notifierLow.Called);
    }

    /// <summary>
    /// Y-33-ün ikinci yarısı: sinif sabiti ilə <see cref="DefaultLimits"/> cədvəli ARASINDA
    /// ziddiyyət olmamalıdır. Əvvəl sinifdə <c>2m</c>, cədvəldə <c>1.00</c> yazılıydı — yəni
    /// «defolt nədir?» sualının iki cavabı var idi.
    /// </summary>
    [Theory]
    [InlineData(SystemLimitKey.OvertimeDailyNormHours)]
    [InlineData(SystemLimitKey.OvertimeWeeklyNormHours)]
    [InlineData(SystemLimitKey.OvertimeNotifyThresholdHours)]
    public void Y33_Class_Fallbacks_Agree_With_DefaultLimits(SystemLimitKey key)
    {
        var fromTable = decimal.Parse(DefaultLimits.Get(key)!, System.Globalization.CultureInfo.InvariantCulture);
        var fromClass = key switch
        {
            SystemLimitKey.OvertimeDailyNormHours => OvertimeTrackingUseCase.DefaultDailyNormHours,
            SystemLimitKey.OvertimeWeeklyNormHours => OvertimeTrackingUseCase.DefaultWeeklyNormHours,
            _ => OvertimeTrackingUseCase.DefaultNotifyThresholdHours,
        };
        Assert.Equal(fromTable, fromClass);
    }

    /// <summary>K-21 görünürlük siyahısı: bu paketin qoşduğu açarlar «işləyir» kimi
    /// göstərilməlidir — əks halda Root paneli istifadəçini yanlış xəbərdar edər.</summary>
    [Theory]
    [InlineData(SystemLimitKey.FineAppealWindowHours)]
    [InlineData(SystemLimitKey.DualControlThresholdMinutes)]
    [InlineData(SystemLimitKey.SalesPointsDisputeWindowHours)]
    [InlineData(SystemLimitKey.OvertimeDailyNormHours)]
    [InlineData(SystemLimitKey.OvertimeWeeklyNormHours)]
    [InlineData(SystemLimitKey.OvertimeNotifyThresholdHours)]
    public void Wired_Keys_Are_Marked_As_Wired(SystemLimitKey key) =>
        Assert.True(SystemLimitUsage.IsWired(key), $"{key} qoşulu OLMALIDIR — pula/vaxta təsir edir.");

    // ═══════════════════════════ köməkçilər ═══════════════════════════ //

    private static readonly DateOnly WorkDay = new(2026, 3, 4);

    private static LeaveRequestAggregate Pending()
    {
        var r = LeaveRequestAggregate.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true,
            allowanceMinutes: 30);
        r.ClaimReturn(T0.AddMinutes(20));
        r.CollectEvents();
        return r;
    }

    private static (LeaveVerificationUseCase Uc, InMemoryFineRepo Fines, InMemoryLeaveRepo Leaves) MakeLeaveUc(
        ISystemLimits limits, DateTimeOffset[] times)
    {
        var leaves = new InMemoryLeaveRepo();
        var fines = new InMemoryFineRepo();
        var clock = new QueueClock(times);
        var audit = new NoopAudit();
        var uc = new LeaveVerificationUseCase(
            leaves, clock, new NoopDispatcher(), audit,
            new FineIssuanceUseCase(fines, new NoopDispatcher(), clock, audit, AlwaysAllowPermissions.Instance),
            limits, TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());
        return (uc, fines, leaves);
    }

    private static Fine MakePendingFine(FineSource source)
    {
        var fine = source is FineSource.ManualCamera
            ? Fine.Issue(Guid.NewGuid(), Tenant, Emp, Store, source, new Money(20m), T0.AddHours(-5),
                fineTypeId: Guid.NewGuid(), issuedBy: Op, photoEvidenceUrl: "spool://queue/abc")
            : Fine.Issue(Guid.NewGuid(), Tenant, Emp, Store, source, new Money(20m), T0.AddHours(-5),
                leaveRequestId: Guid.NewGuid());
        fine.CollectEvents();
        return fine;
    }

    private static InMemoryFineRepo RepoWithPendingFine(FineSource source, out Fine fine)
    {
        fine = MakePendingFine(source);
        var repo = new InMemoryFineRepo();
        repo.Saved[fine.Id] = fine;
        return repo;
    }

    private static FineReviewUseCase MakeFineReviewUc(
        InMemoryFineRepo repo, ISystemLimits limits, IServerClock clock,
        IFineEvidenceSyncReader? evidenceSync = null,
        IFineReviewEmployeeStatusReader? employees = null,
        IPermissionService? permissions = null) =>
        new(repo, permissions ?? TestPermissions.AllowAll(), clock, new NoopDispatcher(), new NoopAudit(),
            limits, evidenceSync, employees);

    private static (SalesPointsUseCase Uc, InMemoryPointsRepo Repo) MakePointsUc(
        ISystemLimits limits, IServerClock? clock = null)
    {
        var repo = new InMemoryPointsRepo();
        var uc = new SalesPointsUseCase(repo, clock ?? new FixedClock(T0), new NoopDispatcher(),
            new NoopAudit(), limits);
        return (uc, repo);
    }

    private static (OvertimeTrackingUseCase Uc, InMemoryOvertimeLog Log, SpyNotifier Notifier) MakeOvertimeUc(
        ISystemLimits limits, decimal workedHours)
    {
        var log = new InMemoryOvertimeLog();
        var provider = new StubWorkedHours(new WorkedSpan(Emp, WorkDay, workedHours, IsMeasurable: true));
        var notifier = new SpyNotifier();
        var uc = new OvertimeTrackingUseCase(
            log, provider, notifier, TestPermissions.AllowAll(), new FixedClock(T0), new NoopAudit(), limits);
        return (uc, log, notifier);
    }

    // ─────────────────────────── saxtalar ─────────────────────────── //

    private sealed class StubEvidenceSync : IFineEvidenceSyncReader
    {
        private readonly HashSet<Guid> _unsynced;
        public StubEvidenceSync(params Guid[] unsynced) => _unsynced = new HashSet<Guid>(unsynced);

        public Task<IReadOnlySet<Guid>> UnsyncedEvidenceIdsAsync(
            TenantScope scope, IReadOnlyList<Guid> fineIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>(fineIds.Where(_unsynced.Contains)));
    }

    private sealed class StubEmployeeStatus : IFineReviewEmployeeStatusReader
    {
        private readonly HashSet<Guid> _active;
        public StubEmployeeStatus(IEnumerable<Guid> activeEmployees) => _active = new HashSet<Guid>(activeEmployees);

        public Task<bool> IsActiveAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(_active.Contains(employeeId));
    }

    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) =>
            Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved[fine.Id] = fine;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryLeaveRepo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequestAggregate> All { get; } = new();

        public Task<LeaveRequestAggregate?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
        {
            foreach (var r in All.Values)
                if (r.TenantId == t && r.EmployeeId == e && r.Status.IsOpen())
                    return Task.FromResult<LeaveRequestAggregate?>(r);
            return Task.FromResult<LeaveRequestAggregate?>(null);
        }
        public Task<LeaveRequestAggregate?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequestAggregate?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) && r.TenantId == t ? r : null);
        public Task SaveAsync(LeaveRequestAggregate request, CancellationToken ct = default)
        {
            All[request.Id] = request;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LeaveRequestAggregate>>(
                All.Values.Where(r => r.TenantId == tenantId
                                      && r.Status == LeaveStatus.PendingReturnVerification
                                      && storeIds.Contains(r.StoreId)).ToList());
    }

    private sealed class InMemoryPointsRepo : IPointsEntryRepository
    {
        public ConcurrentDictionary<Guid, PointsEntry> All { get; } = new();
        public Task<PointsEntry?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var e) && e.TenantId == t ? e : null);
        public Task SaveAsync(PointsEntry entry, CancellationToken ct = default)
        {
            All[entry.Id] = entry;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryOvertimeLog : IOvertimeLogRepository
    {
        private readonly Dictionary<(Guid, DateOnly), OvertimeRecord> _store = new();
        public Task SaveAsync(OvertimeRecord r, CancellationToken ct = default)
        { _store[(r.EmployeeId, r.WorkDate)] = r; return Task.CompletedTask; }
        public Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(Guid t, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OvertimeRecord>>(_store.Values.Where(r => r.WorkDate >= s && r.WorkDate <= e).ToList());
        public Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(Guid t, Guid emp, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OvertimeRecord>>(
                _store.Values.Where(r => r.EmployeeId == emp && r.WorkDate >= s && r.WorkDate <= e).ToList());
    }

    private sealed class StubWorkedHours : IWorkedHoursProvider
    {
        private readonly IReadOnlyList<WorkedSpan> _spans;
        public StubWorkedHours(params WorkedSpan[] spans) => _spans = spans;
        public Task<IReadOnlyList<WorkedSpan>> SpansForAsync(Guid store, DateOnly d, CancellationToken ct = default) =>
            Task.FromResult(_spans.Where(s => s.WorkDate == d).ToList() as IReadOnlyList<WorkedSpan>);
    }

    private sealed class SpyNotifier : IOvertimeNotifier
    {
        public bool Called { get; private set; }
        public Task NotifyOvertimeExceededAsync(Guid t, Guid s, DateOnly d, int count, decimal hrs, CancellationToken ct = default)
        { Called = true; return Task.CompletedTask; }
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class MutableClock : IServerClock
    {
        public MutableClock(DateTimeOffset now) => Now = now;
        public DateTimeOffset Now { get; set; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    /// <summary>Ardıcıl çağırışlara ardıcıl vaxt qaytarır; siyahı bitəndə sonuncu təkrarlanır.</summary>
    private sealed class QueueClock : IServerClock
    {
        private readonly DateTimeOffset[] _times;
        private int _index;
        public QueueClock(DateTimeOffset[] times) => _times = times;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
        {
            var t = _times[Math.Min(_index, _times.Length - 1)];
            _index++;
            return Task.FromResult((t, TimeTrustLevel.ServerVerified));
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
