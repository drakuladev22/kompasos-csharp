using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı use case-i.
///
/// <para>
/// <b>Nə sınmışdı:</b> kadr toplama servisi Infrastructure-də tam yazılmışdı, DI-ə qeyd
/// edilmişdi — lakin ONU ÇAĞIRAN yox idi və nəticəsi HEÇ YERƏ yazılmırdı. Yəni bir nəfər də
/// qeydiyyatdan keçə bilmirdi, üz qapısı isə hər kəs üçün əbədi «tətbiq olunmur» qaytarırdı.
/// </para>
/// </summary>
public class FaceEnrollmentUseCaseTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000010");
    private static readonly Guid Admin = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000010");
    private static readonly Guid Subject = Guid.Parse("cccccccc-0000-0000-0000-000000000010");
    private static readonly Guid Store = Guid.Parse("dddddddd-0000-0000-0000-000000000010");
    private static readonly DateTimeOffset T0 = new(2026, 9, 4, 9, 0, 0, TimeSpan.Zero);

    private static (FaceEnrollmentUseCase Uc, RecordingWriter Writer, StubCapture Capture) Build(
        bool hasPermission = true,
        bool captureSucceeds = true,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        var writer = new RecordingWriter();
        var capture = new StubCapture { Succeeds = captureSucceeds };
        var uc = new FaceEnrollmentUseCase(
            capture, writer, new StubDirectory(), new StubPermissions(hasPermission),
            new DefaultOnlySystemLimits(), new FixedClock(trust), new NoopAudit());
        return (uc, writer, capture);
    }

    private static (TenantScope Scope, StoreScope Stores) Scopes()
    {
        var scope = TenantScope.ForTests(Tenant);
        return (scope, StoreScope.AllStores(scope));
    }

    // ─────────── filialsız (şəbəkə səviyyəli) işçi ───────────
    //
    // NƏ SINMIŞDI (sahib bildirdi, 2026-09-22). «Üz qeydiyyatı» ekranında CEO seçiləndə
    // «Kadr alınmadı» yazılırdı. Kadrla əlaqəsi yox idi: `StoreScope.Assert` QƏSDƏN
    // `ArgumentException` atır ki, çağıran `store_id`-ni doldurmağı unutmasın — CEO, HR və
    // Admin isə heç bir filiala bağlı deyil, yəni `Guid.Empty` orada DOĞRU dəyərdir.
    // Nəticə: şəbəkə səviyyəli heç kim qeydiyyatdan keçə bilmirdi və səbəb görünmürdü.

    [Fact]
    public async Task A_company_wide_actor_can_enroll_an_employee_who_has_no_store()
    {
        var (uc, writer, _) = Build();
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, Subject, Guid.Empty);

        Assert.Equal(FaceEnrollmentOutcome.Ok, r.Outcome);
        Assert.True(writer.Saved.ContainsKey(Subject));
    }

    /// <summary>UI-ın işlətdiyi İKİ FAZALI yol da eyni davranmalıdır.</summary>
    [Fact]
    public async Task The_two_phase_path_also_accepts_an_employee_who_has_no_store()
    {
        var (uc, _, _) = Build();
        var (scope, stores) = Scopes();

        var preview = await uc.CaptureForReviewAsync(scope, stores, Admin, Subject, Guid.Empty);

        Assert.True(preview.CanConfirm);
        Assert.Equal(FaceEnrollmentOutcome.Ok, preview.Result.Outcome);
    }

    /// <summary>
    /// QAPI ZƏİFLƏMİR: mağazaya bağlı rol şəbəkə səviyyəli işçini qeydiyyata sala bilməz.
    /// Rədd İSTİSNA ilə deyil, OXUNAQLI nəticə ilə qayıdır — istifadəçi səbəbi görməlidir.
    /// </summary>
    [Fact]
    public async Task A_store_bound_actor_still_cannot_enroll_an_employee_who_has_no_store()
    {
        var (uc, writer, _) = Build();
        var scope = TenantScope.ForTests(Tenant);
        var oneStore = StoreScope.SingleStore(scope, Store);

        var r = await uc.EnrollAsync(scope, oneStore, Admin, Subject, Guid.Empty);

        Assert.Equal(FaceEnrollmentOutcome.PermissionDenied, r.Outcome);
        Assert.Contains("filiala bağlı deyil", r.Message);
        Assert.False(writer.Saved.ContainsKey(Subject));
    }

    /// <summary>Adi hal toxunulmayıb: yad mağazanın işçisi hələ də bloklanır.</summary>
    [Fact]
    public async Task A_store_bound_actor_still_cannot_reach_another_store()
    {
        var (uc, _, _) = Build();
        var scope = TenantScope.ForTests(Tenant);
        var oneStore = StoreScope.SingleStore(scope, Store);
        var otherStore = Guid.Parse("eeeeeeee-0000-0000-0000-000000000010");

        await Assert.ThrowsAsync<StoreScopeViolationException>(
            () => uc.EnrollAsync(scope, oneStore, Admin, Subject, otherStore));
    }

    // ─────────────── uğurlu yol ───────────────

    [Fact]
    public async Task Successful_enrollment_persists_the_reference_vector()
    {
        var (uc, writer, _) = Build();
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, Subject, Store);

        Assert.Equal(FaceEnrollmentOutcome.Ok, r.Outcome);
        Assert.Equal(T0, r.EnrolledAt);
        Assert.True(writer.Saved.ContainsKey(Subject));
        Assert.Equal(512, writer.Saved[Subject].Length);
    }

    // ─────────────── bənd 1: nəzarətli proses ───────────────

    /// <summary>
    /// Səlahiyyətsiz aktor üçün kamera BELƏ İŞƏ DÜŞMÜR — yoxlama kadr toplamadan ƏVVƏLdir.
    /// </summary>
    [Fact]
    public async Task Without_permission_nothing_is_captured_or_written()
    {
        var (uc, writer, capture) = Build(hasPermission: false);
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, Subject, Store);

        Assert.Equal(FaceEnrollmentOutcome.PermissionDenied, r.Outcome);
        Assert.Equal(0, capture.Calls);
        Assert.Empty(writer.Saved);
    }

    /// <summary>
    /// Bənd 1 — admin ÖZ üzünü qeydiyyata sala bilməz, səlahiyyəti olsa BELƏ. Əks halda
    /// üz qapısı «kimsən» sualına öz cavabını özü yazan bir nəfər üçün mənasız olardı.
    /// </summary>
    [Fact]
    public async Task Self_enrollment_is_forbidden_even_with_full_permission()
    {
        var (uc, writer, capture) = Build(hasPermission: true);
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, subjectId: Admin, Store);

        Assert.Equal(FaceEnrollmentOutcome.SelfEnrollmentForbidden, r.Outcome);
        Assert.Equal(0, capture.Calls);
        Assert.Empty(writer.Saved);
    }

    /// <summary>Store Manager başqa mağazanın işçisinə kameranı yönəldə bilməz.</summary>
    [Fact]
    public async Task Enrolling_an_employee_from_another_store_is_blocked()
    {
        var (uc, _, capture) = Build();
        var scope = TenantScope.ForTests(Tenant);
        var managerScope = StoreScope.ForStores(scope, new[] { Store });

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.EnrollAsync(scope, managerScope, Admin, Subject, Guid.NewGuid()));

        Assert.Equal(0, capture.Calls);
    }

    // ─────────────── fail-closed ───────────────

    /// <summary>
    /// Qeydiyyat tarixi köhnəlmə hesabının BAZASIDIR — doğrulanmamış saatla yazılsa
    /// «bu qeydiyyat 3 ay köhnədir» hesabı da yalan olardı.
    /// </summary>
    [Fact]
    public async Task Untrusted_clock_blocks_the_write()
    {
        var (uc, writer, _) = Build(trust: TimeTrustLevel.Untrusted);
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, Subject, Store);

        Assert.Equal(FaceEnrollmentOutcome.UntrustedClock, r.Outcome);
        Assert.Empty(writer.Saved);
    }

    /// <summary>
    /// Mövcud qeydiyyatın üstündən SÜKUTLA yazılmır: səhvən seçilmiş işçinin etalon
    /// vektorunu bir düymə ilə əvəz etmək onun üz qapısını sındırardı.
    /// </summary>
    [Fact]
    public async Task Existing_enrollment_is_not_overwritten_without_explicit_consent()
    {
        var (uc, writer, _) = Build();
        var (scope, stores) = Scopes();
        writer.PreExisting[Subject] = T0.AddMonths(-3);

        var blocked = await uc.EnrollAsync(scope, stores, Admin, Subject, Store);
        Assert.Equal(FaceEnrollmentOutcome.AlreadyEnrolled, blocked.Outcome);
        Assert.Empty(writer.Saved);

        var allowed = await uc.EnrollAsync(scope, stores, Admin, Subject, Store, allowReEnrollment: true);
        Assert.Equal(FaceEnrollmentOutcome.Ok, allowed.Outcome);
        Assert.True(writer.Saved.ContainsKey(Subject));
    }

    /// <summary>
    /// Kadr toplama uğursuz olanda HEÇ NƏ yazılmır və SƏBƏB daşınır — «alınmadı» mesajı
    /// operatoru kameranı yoxlamağa göndərərdi, halbuki problem işıqlandırma ola bilər.
    /// </summary>
    [Fact]
    public async Task Capture_failure_writes_nothing_and_carries_the_reason()
    {
        var (uc, writer, _) = Build(captureSucceeds: false);
        var (scope, stores) = Scopes();

        var r = await uc.EnrollAsync(scope, stores, Admin, Subject, Store);

        Assert.Equal(FaceEnrollmentOutcome.CaptureFailed, r.Outcome);
        Assert.Equal("Canlılıq yoxlaması keçmədi.", r.Message);
        Assert.Empty(writer.Saved);
    }

    // ─────────────── möhlət ───────────────

    /// <summary>
    /// Möhlət Root açarından oxunur — defolt 7 gün. Əvvəl bu açar heç bir kod tərəfindən
    /// oxunmurdu, yəni Root panelində dəyişmək heç nəyə təsir etmirdi.
    /// </summary>
    [Fact]
    public async Task Grace_comes_from_the_root_limit()
    {
        var (uc, _, _) = Build();
        var (scope, _) = Scopes();

        var grace = await uc.GraceForAsync(scope, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 4));

        Assert.Equal(7, grace.GraceDays);
        Assert.Equal(new DateOnly(2026, 9, 8), grace.Deadline);
    }

    /// <summary>Möhlət mənasızdırsa SQL-ə ümumiyyətlə getmirik — qayda onsuz da sönür.</summary>
    [Fact]
    public async Task Zero_grace_skips_the_directory_query_entirely()
    {
        var directory = new StubDirectory();
        var uc = new FaceEnrollmentUseCase(
            new StubCapture(), new RecordingWriter(), directory, new StubPermissions(true),
            new TestAnnualLeave.OverrideLimits((SystemLimitKey.FaceEnrollmentGraceDays, "0")),
            new FixedClock(), new NoopAudit());

        var facts = await uc.BuildOverdueFactsAsync(TenantScope.ForTests(Tenant), new DateOnly(2026, 9, 4));

        Assert.Empty(facts.Unenrolled);
        Assert.Equal(0, directory.Calls);
    }

    [Fact]
    public async Task Overdue_facts_are_filtered_by_the_cutoff()
    {
        var directory = new StubDirectory();
        var (uc, _, _) = Build();
        var uc2 = new FaceEnrollmentUseCase(
            new StubCapture(), new RecordingWriter(), directory, new StubPermissions(true),
            new DefaultOnlySystemLimits(), new FixedClock(), new NoopAudit());

        var facts = await uc2.BuildOverdueFactsAsync(TenantScope.ForTests(Tenant), new DateOnly(2026, 9, 4));

        Assert.Equal(7, facts.GraceDays);
        Assert.Equal(new DateOnly(2026, 8, 28), directory.LastCutoff);
    }

    // ─────────────── qoşqu ───────────────

    private sealed class StubCapture : IFaceCaptureService
    {
        public bool Succeeds { get; set; } = true;
        public int Calls { get; private set; }
        public bool IsReady => true;

        public Task<FaceCaptureResult> CaptureEnrollmentAsync(Guid employeeId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Succeeds
                ? new FaceCaptureResult(new float[512], LivenessScore: 0.95)
                : new FaceCaptureResult(null, "liveness_failed", "Canlılıq yoxlaması keçmədi.", 0.2));
        }
    }

    private sealed class RecordingWriter : IFaceEnrollmentWriter
    {
        public ConcurrentDictionary<Guid, float[]> Saved { get; } = new();
        public Dictionary<Guid, DateTimeOffset> PreExisting { get; } = new();

        public Task SaveAsync(TenantScope scope, Guid employeeId, float[] embedding,
            DateTimeOffset enrolledAt, CancellationToken ct = default)
        { Saved[employeeId] = embedding; return Task.CompletedTask; }

        public Task<DateTimeOffset?> GetEnrolledAtAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(PreExisting.TryGetValue(employeeId, out var at) ? at : (DateTimeOffset?)null);
    }

    private sealed class StubDirectory : IFaceEnrollmentDirectory
    {
        public int Calls { get; private set; }
        public DateOnly? LastCutoff { get; private set; }

        public Task<IReadOnlyList<UnenrolledEmployee>> ListUnenrolledAsync(
            TenantScope scope, DateOnly? hiredBefore = null, int limit = 500, CancellationToken ct = default)
        {
            Calls++;
            LastCutoff = hiredBefore;
            return Task.FromResult<IReadOnlyList<UnenrolledEmployee>>(Array.Empty<UnenrolledEmployee>());
        }
    }

    private sealed class StubPermissions : IPermissionService
    {
        private readonly bool _allow;
        public StubPermissions(bool allow) => _allow = allow;

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default)
            => Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly TimeTrustLevel _trust;
        public FixedClock(TimeTrustLevel trust = TimeTrustLevel.ServerVerified) => _trust = trust;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, _trust));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
