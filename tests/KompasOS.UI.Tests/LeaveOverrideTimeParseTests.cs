using System;
using KompasOS.UI.ViewModels.Camera;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Tapıntı #11 (bloker) — vaxt düzəlişində operator YERLİ saat yazır.
///
/// <para>
/// <b>Nə sınmışdı:</b> növbə ekranı bütün vaxtları <c>ToLocalTime()</c> ilə göstərir, amma
/// operatorun yazdığı «HH:mm» <c>requestedTime.UtcDateTime.Date</c> + sıfır ofsetlə qurulurdu.
/// Yəni giriş UTC kimi oxunurdu: UTC+4 mağazada «09:00» domenə 09:00Z (yerli 13:00) kimi
/// gedirdi və cərimə tam 4 saat sürüşürdü — həm işçinin ziyanına, həm xeyrinə.
/// </para>
/// <para>
/// <b>Niyə qurşaq testə ötürülür:</b> <c>TimeZoneInfo.Local</c> test maşınından asılıdır;
/// qurşağı açıq versək test CI-də də, Bakıda da eyni nəticəni verir.
/// </para>
/// </summary>
public class LeaveOverrideTimeParseTests
{
    // Bakı: UTC+4, yay saatı yoxdur — sabit ofset testi determinist saxlayır.
    private static readonly TimeZoneInfo Baku =
        TimeZoneInfo.CreateCustomTimeZone("test-utc+4", TimeSpan.FromHours(4), "UTC+4", "UTC+4");

    [Fact]
    public void Operator_Typed_Time_Is_Read_In_The_Store_Calendar_Not_As_Utc()
    {
        // İşçi yerli 08:00-da (04:00Z) çıxıb; operator faktiki qayıdışı yerli 09:00 kimi göstərir.
        var requested = new DateTimeOffset(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);

        Assert.True(LeaveVerificationQueueViewModel.TryParseTimeToday("09:00", requested, out var parsed, Baku));

        // Gözlənilən 05:00Z (= yerli 09:00). Səhv davranış 09:00Z (= yerli 13:00) verirdi.
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 5, 0, 0, TimeSpan.Zero), parsed.ToUniversalTime());
    }

    [Fact]
    public void Time_Before_The_Request_Rolls_To_The_Next_Day_Overnight_Shift()
    {
        // Gecə növbəsi: yerli 23:30-da (19:30Z) çıxış, qayıdış yerli 00:15 → ERTƏSİ gün.
        var requested = new DateTimeOffset(2026, 3, 10, 19, 30, 0, TimeSpan.Zero);

        Assert.True(LeaveVerificationQueueViewModel.TryParseTimeToday("00:15", requested, out var parsed, Baku));

        Assert.Equal(new DateTimeOffset(2026, 3, 10, 20, 15, 0, TimeSpan.Zero), parsed.ToUniversalTime());
        Assert.True(parsed > requested);
    }

    [Fact]
    public void Invalid_Text_Is_Rejected_Without_Throwing()
    {
        var requested = new DateTimeOffset(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);
        Assert.False(LeaveVerificationQueueViewModel.TryParseTimeToday("doqquz", requested, out _, Baku));
    }
}
