using System;
using System.IO;
using System.Text;
using KompasOS.UI.Views.Shared;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Fasiləyə çıxışda PIN YOXLANIR, dəyişdirilmir (canlı QA, 2026-09-26).
///
/// <para>
/// Şəxsi kabinetdə «Fasiləyə çıx» basanda pəncərə «Yeni PIN» və «Təkrar daxil edin»
/// soruşurdu — PIN-təyin rejimi. İşçi PIN-ini dəyişdiyini sanırdı; üstəlik yeni-PIN
/// siyasəti (uzunluq) mövcud PIN-ə tətbiq edilirdi. İndi tək sahəli yoxlama rejimi var.
/// </para>
/// </summary>
public class BreakPinAsksForTheExistingPinTests
{
    [Fact]
    public void The_check_mode_is_a_single_plain_pin_field()
    {
        Assert.True(SecretInputRules.IsSingleField(SecretKind.PinCheck));
        Assert.Equal("PIN", SecretInputRules.PrimaryLabel(SecretKind.PinCheck));
        Assert.DoesNotContain("Yeni", SecretInputRules.PrimaryLabel(SecretKind.PinCheck), StringComparison.Ordinal);

        // Təkrar sahəsi olmadan qəbul olunur.
        Assert.True(SecretInputRules.IsAcceptable(SecretKind.PinCheck, "4826", confirm: null));
    }

    [Fact]
    public void The_check_mode_accepts_only_digits_and_no_empty_input()
    {
        Assert.False(SecretInputRules.IsAcceptable(SecretKind.PinCheck, "", null));
        Assert.False(SecretInputRules.IsAcceptable(SecretKind.PinCheck, "48a6", null));
        Assert.False(SecretInputRules.IsAcceptableInput(SecretKind.PinCheck, "x"));
        Assert.True(SecretInputRules.IsAcceptableInput(SecretKind.PinCheck, "7"));
    }

    [Fact]
    public void Setting_a_new_pin_still_needs_the_repeat()
    {
        Assert.False(SecretInputRules.IsSingleField(SecretKind.Pin));
        Assert.False(SecretInputRules.IsAcceptable(SecretKind.Pin, "4826", confirm: null));
    }

    /// <summary>Şəxsi kabinet fasilə axını məhz yoxlama rejimini açır.</summary>
    [Fact]
    public void My_day_break_uses_the_existing_pin_prompt()
    {
        var src = File.ReadAllText(Path.Combine(UiRoot(), "ViewModels", "MyDay", "MyDayViewModel.cs"), Encoding.UTF8);

        Assert.Contains("SecretInputWindow.PromptExistingPin(", src, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretInputWindow.PromptPin(", src, StringComparison.Ordinal);
    }

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
