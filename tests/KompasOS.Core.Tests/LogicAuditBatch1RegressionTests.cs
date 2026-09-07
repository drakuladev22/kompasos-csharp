using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Məntiq auditinin 1-ci dəstəsi üçün regressiya testləri — hər biri KONKRET tapıntını
/// kilidləyir və düzəlişdən əvvəl SINIRDI.
/// </summary>
public class LogicAuditBatch1RegressionTests
{
    // ═══════════════ #13 — dual-control taymautu 0 ═══════════════

    /// <summary>
    /// <b>Nə sınmışdı:</b> <c>DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES</c> 0 (və ya parse
    /// olunmayan dəyər — oxucu belədə 0 qaytarır) olduqda <c>ExpireOverride</c> HƏR
    /// gözləyən vaxt düzəlişini ləğv edirdi: <c>WaitingMinutes</c> həmişə ≥ 0-dır, ona görə
    /// <c>waiting &lt; 0</c> heç vaxt doğru olmur. Yəni bir korlanmış konfiqurasiya sətri
    /// bütün dual-control yolunu öldürürdü və heç bir xəbərdarlıq yox idi.
    /// </summary>
    [Fact]
    public void Zero_dual_control_timeout_does_not_expire_a_pending_override()
    {
        var request = PendingOverride(out var applied);

        // Taymaut 0 — düzəliş DƏRHAL ölməməlidir.
        Assert.False(request.ExpireOverride(applied.AddMinutes(5), timeoutMinutes: 0));
        Assert.True(request.Override!.IsPendingApproval);

        // Mənfi dəyər də eyni cür təhlükəsizdir.
        Assert.False(request.ExpireOverride(applied.AddMinutes(5), timeoutMinutes: -30));
    }

    /// <summary>Real taymaut isə İŞLƏYİR — qapı sadəcə qüsurlu dəyəri süzür.</summary>
    [Fact]
    public void A_positive_timeout_still_expires_an_overdue_override()
    {
        var request = PendingOverride(out var applied);

        Assert.False(request.ExpireOverride(applied.AddMinutes(29), timeoutMinutes: 30));
        Assert.True(request.ExpireOverride(applied.AddMinutes(31), timeoutMinutes: 30));
    }

    /// <summary>Normallaşdırma SPEC defoltunu (480 dəq) qaytarır.</summary>
    [Theory]
    [InlineData(0, 480)]
    [InlineData(-1, 480)]
    [InlineData(30, 30)]
    public void Timeout_normalisation_falls_back_to_the_spec_default(int raw, int expected)
        => Assert.Equal(expected, LeaveRequest.NormalizeDualControlApprovalTimeout(raw));

    /// <summary>Kod defoltu ilə <see cref="DefaultLimits"/> sətri EYNİ rəqəm olmalıdır.</summary>
    [Fact]
    public async Task The_code_default_matches_the_system_limits_row()
    {
        var limits = new DefaultOnlySystemLimits();
#pragma warning disable CS0618 // tenant-siz oxu: bu test yalnız DEFOLT sətrini yoxlayır
        var fromLimits = await limits.GetIntAsync(SystemLimitKey.DualControlApprovalTimeoutMinutes);
#pragma warning restore CS0618

        Assert.Equal(fromLimits, LeaveRequest.DefaultDualControlApprovalTimeoutMinutes);
    }

    // ═══════════════ #5 — icmalda silinmiş cərimə ═══════════════

    /// <summary>
    /// <b>Nə sınmışdı:</b> görünmə qaydası <c>Status is not PendingReview</c> idi.
    /// «İcmalda Sil» (<c>DiscardInReview</c>) isə statusu <c>Reversed</c>-ə çevirir və
    /// <c>PublishedAt</c>-i NULL saxlayır — yəni heç vaxt nəşr olunmamış, İCMALDAN
    /// SİLİNMİŞ cərimə işçinin kiosk kartında «(ləğv edilib)» kimi görünürdü. Üstəlik
    /// etiraz qapıları da açıq idi: <c>AppealWindowClosesAt</c> NULL olduğu üçün
    /// <c>IsAppealWindowOpen</c> həmişə <c>true</c> qaytarır, yəni işçi mövcud olmamış
    /// cəriməyə MÜDDƏTSİZ etiraz göndərə bilirdi.
    /// </summary>
    [Fact]
    public void A_fine_discarded_in_review_is_never_visible_to_the_employee()
    {
        var fine = Fine.Issue(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            FineSource.AutoDelay, new Money(50m),
            new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
            leaveRequestId: Guid.NewGuid());

        Assert.False(fine.IsVisibleToEmployee);   // PENDING_REVIEW — onsuz da görünmür

        fine.DiscardInReview(
            Guid.NewGuid(), new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero),
            "İcmalda silindi — kamera qeydi pozuntunu təsdiqləmədi.");

        Assert.Equal(FineStatus.Reversed, fine.Status);
        Assert.False(fine.IsVisibleToEmployee);   // ← əvvəl TRUE idi
    }

    /// <summary>Nəşr olunmuş cərimə isə GÖRÜNÜR — qapı yalnız nəşr faktına baxır.</summary>
    [Fact]
    public void A_published_fine_stays_visible_even_after_it_is_reversed()
    {
        var t0 = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var fine = Fine.Issue(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            FineSource.AutoDelay, new Money(50m), t0, leaveRequestId: Guid.NewGuid());

        fine.Publish(Guid.NewGuid(), t0.AddDays(1));
        Assert.True(fine.IsVisibleToEmployee);

        // Etiraz qazanılıb: sətir işçiyə GÖRÜNMƏYƏ DAVAM EDİR (nəticəni görməlidir).
        fine.Reverse(Guid.NewGuid(), t0.AddDays(2), "Etiraz təmin edildi — kamera qeydi işçini təsdiqlədi.");
        Assert.True(fine.IsVisibleToEmployee);
    }

    // ═══════════════ qoşqular ═══════════════

    /// <summary>Təsdiq gözləyən vaxt düzəlişi olan icazə sətri qurur.</summary>
    private static LeaveRequest PendingOverride(out DateTimeOffset appliedAt)
    {
        var t0 = new DateTimeOffset(2026, 3, 10, 8, 0, 0, TimeSpan.Zero);
        var request = LeaveRequest.Open(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            t0, employeeIsInStore: true, leaveTypeId: null, allowanceMinutes: 30,
            ntpVerified: true);

        request.ClaimReturn(t0.AddMinutes(120));

        // 120 dəq fərq 30 dəqiqəlik həddi aşır → ikinci təsdiq tələb olunur.
        appliedAt = t0.AddMinutes(125);
        request.ApplyManualOverride(
            Guid.NewGuid(), t0.AddMinutes(35), appliedAt,
            "Kamera qeydinə görə işçi 08:35-də qayıdıb.", dualControlThresholdMinutes: 30);

        Assert.True(request.Override!.IsPendingApproval);
        return request;
    }
}
