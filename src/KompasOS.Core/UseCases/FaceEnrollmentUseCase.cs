using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// FAZA 6 / Y-10 — üz QEYDİYYATI axını (Python <c>FaceEnrollmentUseCase</c> portu).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>FaceEnrollmentService</c> (5-kadr ortalama, liveness, keyfiyyət
/// süzgəci) Infrastructure-də TAM yazılmışdı və DI-ə qeyd edilmişdi — LAKİN heç kim onu
/// çağırmırdı və nəticəsi HEÇ YERƏ yazılmırdı. Yəni bir nəfər də qeydiyyatdan keçə bilmirdi
/// və üz qapısı hər kəs üçün əbədi «tətbiq olunmur» vəziyyətində qalırdı.
/// </para>
///
/// <para>
/// <b>Bənd 1 — qeydiyyat NƏZARƏTLİ prosesdir:</b> yalnız <c>can_manage_employees</c>
/// sahibi apara bilər, VƏ ÖZÜ ÜÇÜN APARA BİLMƏZ. İkinci qadağa ayrıca yoxlanılır: HR admini
/// də öz üzünü qeydiyyata salsaydı, üz qapısı «kimsən» sualına öz cavabını özü yazan bir
/// nəfər üçün mənasız olardı. Sükutla «heç nə etmə» DEYİL — açıq nəticə qaytarılır,
/// çünki operator düyməni basıb və cavab gözləyir.
/// </para>
/// </summary>
public sealed class FaceEnrollmentUseCase
{
    private readonly IFaceCaptureService _capture;
    private readonly IFaceEnrollmentWriter _writer;
    private readonly IFaceEnrollmentDirectory _directory;
    private readonly IPermissionService _permissions;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public FaceEnrollmentUseCase(
        IFaceCaptureService capture,
        IFaceEnrollmentWriter writer,
        IFaceEnrollmentDirectory directory,
        IPermissionService permissions,
        ISystemLimits limits,
        IServerClock clock,
        IAuditLog audit)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// İşçinin üzünü qeydiyyata salır (və ya yenidən salır).
    /// </summary>
    /// <param name="allowReEnrollment">
    /// <c>false</c> — mövcud qeydiyyatın ÜSTÜNDƏN yazılmır. Qəsdən belədir: səhvən seçilmiş
    /// işçinin etalon vektorunu bir düymə ilə əvəz etmək onun üz qapısını sındırardı və
    /// köhnə vektor geri qaytarıla bilməzdi.
    /// </param>
    public async Task<FaceEnrollmentResult> EnrollAsync(
        TenantScope scope, StoreScope actorStoreScope,
        Guid actorId, Guid subjectId, Guid subjectStoreId,
        bool allowReEnrollment = false,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Mağaza sərhədi — kameranı hər hansı mağazanın işçisinə yönəltmək olmaz.
        actorStoreScope.Assert(subjectStoreId, "face.enroll");

        // Bənd 1a — səlahiyyət.
        if (!await _permissions
                .HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanManageEmployees), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("face.enroll.denied_permission", actorId, scope, ct).ConfigureAwait(false);
            return new FaceEnrollmentResult(FaceEnrollmentOutcome.PermissionDenied,
                "Üz qeydiyyatı üçün «işçiləri idarə et» səlahiyyəti tələb olunur.");
        }

        // Bənd 1b — ÖZÜNƏ qeydiyyat QADAĞANDIR, səlahiyyətdən ASILI OLMAYARAQ.
        if (actorId == subjectId)
        {
            await _audit.WriteAsync("face.enroll.denied_self", actorId, scope, ct).ConfigureAwait(false);
            return new FaceEnrollmentResult(FaceEnrollmentOutcome.SelfEnrollmentForbidden,
                "Öz üzünüzü qeydiyyata sala bilməzsiniz — proses ikinci şəxsin iştirakını tələb edir.");
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Qeydiyyat tarixi köhnəlmə hesabının BAZASIDIR — doğrulanmamış saatla yazılsa
            // «bu qeydiyyat 3 ay köhnədir» hesabı da yalan olardı.
            await _audit.WriteAsync("face.enroll.untrusted_clock", actorId, scope, ct).ConfigureAwait(false);
            return new FaceEnrollmentResult(FaceEnrollmentOutcome.UntrustedClock,
                "Server saatı doğrulanmayıb — qeydiyyat yazılmadı.");
        }

        if (!allowReEnrollment)
        {
            var existing = await _writer.GetEnrolledAtAsync(scope, subjectId, ct).ConfigureAwait(false);
            if (existing is not null)
                return new FaceEnrollmentResult(FaceEnrollmentOutcome.AlreadyEnrolled,
                    "Bu işçinin üz qeydiyyatı artıq mövcuddur. Dəyişmək üçün «Yenidən qeydiyyat» seçin.");
        }

        var capture = await _capture.CaptureEnrollmentAsync(subjectId, ct).ConfigureAwait(false);
        if (capture.Embedding is null)
        {
            await _audit.WriteAsync($"face.enroll.capture_failed:{capture.FailureCode}", subjectId, scope, ct)
                .ConfigureAwait(false);
            return new FaceEnrollmentResult(FaceEnrollmentOutcome.CaptureFailed, capture.FailureMessage);
        }

        await _writer.SaveAsync(scope, subjectId, capture.Embedding, now, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            $"face.enroll.saved:{(allowReEnrollment ? "re" : "new")}", subjectId, scope, ct).ConfigureAwait(false);

        return new FaceEnrollmentResult(FaceEnrollmentOutcome.Ok, null, now);
    }

    /// <summary>
    /// Möhlət mənzərəsi — ekranın oxuduğu TƏK mənbə.
    /// <para>
    /// Sayğac ekranda hesablansaydı eyni qayda iki yerdə yaşayardı (bax
    /// <see cref="FaceEnrollmentPolicy"/> şərhi) və Root dəyəri dəyişəndə biri köhnə qalardı.
    /// </para>
    /// </summary>
    public async Task<FaceEnrollmentGrace> GraceForAsync(
        TenantScope scope, DateOnly? hireDate, DateOnly today, CancellationToken ct = default)
    {
        var graceDays = await _limits
            .GetIntAsync(scope, SystemLimitKey.FaceEnrollmentGraceDays, ct).ConfigureAwait(false);
        return FaceEnrollmentPolicy.GraceFor(graceDays, hireDate, today);
    }

    /// <summary>
    /// Möhləti keçmiş, qeydiyyatsız işçilər — aşkarlama qaydasının fakt dəsti.
    /// <para>
    /// Möhlət 0/mənfidirsə BOŞ fakt dəsti qaytarılır və SQL-ə ümumiyyətlə getmirik:
    /// qayda onsuz da sönür.
    /// </para>
    /// </summary>
    public async Task<Domain.Exceptions.OverdueFaceEnrollmentFacts> BuildOverdueFactsAsync(
        TenantScope scope, DateOnly today, CancellationToken ct = default)
    {
        var graceDays = await _limits
            .GetIntAsync(scope, SystemLimitKey.FaceEnrollmentGraceDays, ct).ConfigureAwait(false);

        if (graceDays <= 0)
            return new Domain.Exceptions.OverdueFaceEnrollmentFacts(
                today, graceDays, Array.Empty<UnenrolledEmployee>());

        var cutoff = FaceEnrollmentPolicy.OverdueCutoff(graceDays, today);
        var people = await _directory.ListUnenrolledAsync(scope, cutoff, ct: ct).ConfigureAwait(false);
        return new Domain.Exceptions.OverdueFaceEnrollmentFacts(today, graceDays, people);
    }
}

public enum FaceEnrollmentOutcome
{
    Ok = 0,
    PermissionDenied = 1,

    /// <summary>Bənd 1 — admin öz üzünü qeydiyyata sala bilməz.</summary>
    SelfEnrollmentForbidden = 2,
    UntrustedClock = 3,
    AlreadyEnrolled = 4,

    /// <summary>Kamera/model/liveness nasazlığı — vektor ALINMADI, heç nə yazılmadı.</summary>
    CaptureFailed = 5,
}

public sealed record FaceEnrollmentResult(
    FaceEnrollmentOutcome Outcome, string? Message, DateTimeOffset? EnrolledAt = null);
