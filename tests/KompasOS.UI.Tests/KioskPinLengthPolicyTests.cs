using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.RootControl;
using KompasOS.UI.ViewModels.Kiosk;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// TAPINTI #6 — <b>PIN uzunluğu kioskda 4-ə sabitlənmişdi.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>KioskPinPadViewModel</c> və <c>BreakPinDialog</c> hər ikisi
/// <c>const int MaxPinLen = 4</c> saxlayırdı, halbuki <c>PinPolicy</c> 4–8 aralığını
/// bildirirdi və HR ekranı həmin aralıqda PIN yaratmağa İCAZƏ VERİRDİ. Nəticə yalnız
/// konfiqurasiya boşluğu deyildi: 6 rəqəmli PIN alan işçi kioskda HEÇ VAXT giriş edə
/// bilmirdi, çünki pad 4-cü rəqəmdən sonra avtomatik göndərirdi və PIN həmişə səhv çıxırdı.
/// Root panelində isə uzunluq üçün parametr ÜMUMİYYƏTLƏ yox idi.
/// </para>
/// </summary>
public class KioskPinLengthPolicyTests
{
    /// <summary>
    /// Defolt davranış DƏYİŞMƏMƏLİDİR: 4 rəqəm daxil ediləndə PIN avtomatik göndərilir.
    /// <para>
    /// Bu, mövcud müştərilər üçün kritikdir — hər işçi gündə dəfələrlə PIN daxil edir və
    /// əlavə «Təsdiq» kliki tələb etmək səbəbsiz reqressiya olardı.
    /// </para>
    /// </summary>
    [Fact]
    public void With_the_default_policy_a_four_digit_pin_submits_automatically()
    {
        var vm = new KioskPinPadViewModel();
        string? captured = null;
        vm.PinCompleted += (_, pin) => captured = pin;

        foreach (var d in "1234") vm.AppendDigitCommand.Execute(d.ToString());

        Assert.Equal("1234", captured);
        Assert.Equal(string.Empty, vm.Pin);   // pad növbəti işçi üçün təmizlənir
    }

    /// <summary>Root 6 rəqəm təyin edəndə pad 4-də DAYANMIR və 6-da göndərir.</summary>
    [Fact]
    public void A_six_digit_policy_submits_at_six_not_at_four()
    {
        var vm = new KioskPinPadViewModel
        {
            Policy = PinPolicy.From(rawMaxFailedAttempts: 5, rawLockoutMinutes: 15,
                                    rawMinPinLength: 6, rawMaxPinLength: 6),
        };
        string? captured = null;
        vm.PinCompleted += (_, pin) => captured = pin;

        foreach (var d in "1234") vm.AppendDigitCommand.Execute(d.ToString());
        Assert.Null(captured);                 // ← əvvəl BURADA göndərilirdi
        Assert.Equal("1234", vm.Pin);

        foreach (var d in "56") vm.AppendDigitCommand.Execute(d.ToString());
        Assert.Equal("123456", captured);
    }

    /// <summary>
    /// Dəyişkən aralıqda (min &lt; max) pad avtomatik göndərmir — işçinin PIN-inin neçə
    /// rəqəm olduğunu bilmir. Minimuma çatanda «Təsdiq» aktivləşir.
    /// </summary>
    [Fact]
    public void With_a_range_policy_submission_is_explicit_and_gated_by_the_minimum()
    {
        var vm = new KioskPinPadViewModel
        {
            Policy = PinPolicy.From(5, 15, rawMinPinLength: 4, rawMaxPinLength: 8),
        };
        string? captured = null;
        vm.PinCompleted += (_, pin) => captured = pin;

        foreach (var d in "123") vm.AppendDigitCommand.Execute(d.ToString());
        Assert.False(vm.CanSubmit);            // minimumdan qısa
        Assert.False(vm.SubmitCommand.CanExecute(null));

        vm.AppendDigitCommand.Execute("4");
        Assert.Null(captured);                 // avtomatik göndərilmir (max 8-dir)
        Assert.True(vm.CanSubmit);

        vm.SubmitCommand.Execute(null);
        Assert.Equal("1234", captured);
    }

    /// <summary>Maksimumdan artıq rəqəm QƏBUL EDİLMİR.</summary>
    [Fact]
    public void Digits_beyond_the_maximum_are_ignored()
    {
        var vm = new KioskPinPadViewModel
        {
            Policy = PinPolicy.From(5, 15, rawMinPinLength: 4, rawMaxPinLength: 4),
        };
        var count = 0;
        vm.PinCompleted += (_, _) => count++;

        foreach (var d in "123456") vm.AppendDigitCommand.Execute(d.ToString());

        // 4-də göndərildi, qalan iki rəqəm YENİ PIN-in başlanğıcı oldu.
        Assert.Equal(1, count);
        Assert.Equal("56", vm.Pin);
    }

    /// <summary>
    /// Root min &gt; max yazsa dəyərlər yer dəyişir, istisna ATILMIR — səhv konfiqurasiya
    /// bütün kioskları bloklamamalıdır.
    /// </summary>
    [Fact]
    public void An_inverted_range_is_repaired_not_rejected()
    {
        var policy = PinPolicy.From(5, 15, rawMinPinLength: 8, rawMaxPinLength: 4);

        Assert.Equal(4, policy.MinPinLength);
        Assert.Equal(8, policy.MaxPinLength);
    }

    /// <summary>
    /// Kod defoltu, <see cref="DefaultLimits"/> və Root kataloqu EYNİ rəqəmi göstərməlidir —
    /// fərq olsaydı «Defolta qaytar» düyməsi kioskun işlətdiyindən başqa dəyər yazardı.
    /// </summary>
    [Fact]
    public void The_pin_length_defaults_agree_across_all_three_sources()
    {
        Assert.Equal("4", DefaultLimits.Values[SystemLimitKey.PinMinLength]);
        Assert.Equal("4", DefaultLimits.Values[SystemLimitKey.PinMaxLength]);

        Assert.Equal(PinPolicy.Default.MinPinLength.ToString(), DefaultLimits.Values[SystemLimitKey.PinMinLength]);
        Assert.Equal(PinPolicy.Default.MaxPinLength.ToString(), DefaultLimits.Values[SystemLimitKey.PinMaxLength]);

        Assert.Equal("4", RootControlCatalog.TryFind("PIN_MIN_LENGTH")!.DefaultRaw);
        Assert.Equal("4", RootControlCatalog.TryFind("PIN_MAX_LENGTH")!.DefaultRaw);
    }
}
