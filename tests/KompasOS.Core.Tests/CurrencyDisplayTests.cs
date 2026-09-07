using KompasOS.Core.Domain.ValueObjects;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// #77 — valyuta kodunun TƏK mənbədən gəldiyinin zəmanəti.
///
/// <para>
/// <b>Niyə bu test var:</b> «AZN» beş müstəqil yerdə sabit yazılmışdı. Biri dəyişəndə
/// digərlərinin dəyişməməsi eyni ekranda iki fərqli valyuta göstərərdi — bu test
/// <see cref="Money"/>-nin ayrıca sabit saxlamadığını sübut edir.
/// </para>
/// </summary>
/// <remarks>
/// <b>Qlobal vəziyyət və paralellik:</b> <see cref="CurrencyDisplay"/> proses üzrə TƏKDİR,
/// yəni bu testlər onu müvəqqəti dəyişir. xUnit eyni sinifdəki testləri ARDICIL qaçırır, ona
/// görə testlər bir-birini pozmur; başqa siniflərdə isə valyuta mətninə bağlı iddia YOXDUR
/// (yoxlanılıb). Belə bir iddia əlavə edilsə, o test bu sinifin kolleksiyasına salınmalıdır —
/// əks halda nadir, təkrarlanmayan uğursuzluq yaranar.
/// </remarks>
public sealed class CurrencyDisplayTests
{
    [Fact]
    public void Money_follows_the_configured_currency()
    {
        try
        {
            Assert.True(CurrencyDisplay.Configure("TRY"));
            Assert.Equal("TRY", Money.Currency);
            Assert.Equal("12.50 TRY", new Money(12.5m).ToString());
        }
        finally
        {
            CurrencyDisplay.ResetToDefault();
        }
    }

    [Fact]
    public void Default_is_azn()
    {
        CurrencyDisplay.ResetToDefault();
        Assert.Equal("AZN", CurrencyDisplay.Code);
        Assert.Equal("50.00 AZN", new Money(50m).ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AZ")]          // qısa
    [InlineData("MANAT")]       // uzun
    [InlineData("AZ1")]         // rəqəm
    [InlineData("50 AZN nağd")] // paneldə səhvən yazılmış cümlə
    public void Invalid_codes_keep_the_previous_value(string? bad)
    {
        CurrencyDisplay.ResetToDefault();
        Assert.False(CurrencyDisplay.Configure(bad));

        // ƏSAS ZƏMANƏT: səhv dəyər valyutanı SİLMİR. Silinsəydi hər məbləğ yanında
        // heç nə görünməzdi və «50» rəqəmi nə olduğu bilinməz qalardı.
        Assert.Equal("AZN", CurrencyDisplay.Code);
    }

    [Fact]
    public void Lowercase_is_normalised()
    {
        try
        {
            Assert.True(CurrencyDisplay.Configure(" usd "));
            Assert.Equal("USD", CurrencyDisplay.Code);
        }
        finally
        {
            CurrencyDisplay.ResetToDefault();
        }
    }
}
