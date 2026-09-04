using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ValueObjects;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="FineSharePolicy"/> — cərimə məbləğinin sahibkar payına bölünməsi.
/// Bu bölgü heç bir pul kəsintisini dəyişmir, ona görə testlərin ağırlığı
/// RİYAZİ ZƏMANƏTDƏDİR: pay + qalıq HƏMİŞƏ tam məbləğə bərabər olmalıdır.
/// </summary>
public class FineSharePolicyTests
{
    [Fact]
    public void Disabled_Keeps_Everything_In_Remainder()
    {
        var policy = FineSharePolicy.Disabled;
        var full = new Money(100m);

        Assert.False(policy.IsConfigured);
        Assert.Equal(Money.Zero, policy.OwnerShareOf(full));
        Assert.Equal(full, policy.RemainderOf(full));
        Assert.Contains("Söndürülüb", policy.StatusAz);
    }

    [Fact]
    public void Seventy_Percent_Of_Hundred_Splits_70_30()
    {
        // İstifadəçinin verdiyi konkret nümunə: 100 AZN cərimə, 70% sahibkara.
        var policy = FineSharePolicy.From(70m);
        var full = new Money(100m);

        Assert.Equal(new Money(70m), policy.OwnerShareOf(full));
        Assert.Equal(new Money(30m), policy.RemainderOf(full));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(33)]
    [InlineData(50)]
    [InlineData(70)]
    [InlineData(99)]
    [InlineData(100)]
    public void Owner_Share_Plus_Remainder_Always_Equals_Full(decimal percent)
    {
        var policy = FineSharePolicy.From(percent);
        // Yuvarlaqlaşdırmanı təkbətək sınayan «çirkli» məbləğlər — mühasib faylda
        // SUM(K:K) + SUM(L:L) = SUM(G:G) gözləyir, 0.01 sürüşmə belə qəbuledilməzdir.
        decimal[] amounts = { 0m, 0.01m, 0.05m, 0.07m, 33.33m, 99.99m, 100m, 1234.56m, 7777.77m };

        foreach (var raw in amounts)
        {
            var full = new Money(raw);
            var owner = policy.OwnerShareOf(full);
            var remainder = policy.RemainderOf(full);
            Assert.Equal(full, owner + remainder);
        }
    }

    [Fact]
    public void Remainder_Is_Subtraction_Not_Second_Rounding()
    {
        // 0.05 AZN @ 50%: hər iki tərəfi ayrıca yuvarlaqlaşdırsaydıq
        //   0.05 × 50% = 0.025 → 0.03  VƏ  0.05 × 50% = 0.025 → 0.03  ⇒ cəm 0.06 ≠ 0.05.
        // Çıxma bunu mümkünsüz edir.
        var policy = FineSharePolicy.From(50m);
        var full = new Money(0.05m);

        var owner = policy.OwnerShareOf(full);
        var remainder = policy.RemainderOf(full);

        Assert.Equal(new Money(0.03m), owner);        // ROUND_HALF_UP
        Assert.Equal(new Money(0.02m), remainder);    // 0.05 − 0.03
        Assert.Equal(full, owner + remainder);
    }

    [Fact]
    public void Thirty_Three_Thirty_Three_At_Seventy_Rounds_Down()
    {
        var policy = FineSharePolicy.From(70m);
        var full = new Money(33.33m);

        Assert.Equal(new Money(23.33m), policy.OwnerShareOf(full));   // 23.331 → 23.33
        Assert.Equal(new Money(10.00m), policy.RemainderOf(full));
    }

    [Fact]
    public void Hundred_Percent_Leaves_Nothing_In_Remainder()
    {
        var policy = FineSharePolicy.From(100m);
        var full = new Money(250m);

        Assert.Equal(full, policy.OwnerShareOf(full));
        Assert.Equal(Money.Zero, policy.RemainderOf(full));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(0)]
    public void Non_Positive_Percent_Becomes_Disabled(decimal raw)
    {
        var policy = FineSharePolicy.From(raw);
        Assert.False(policy.IsConfigured);
        Assert.Equal(0m, policy.OwnerSharePercent);
    }

    [Theory]
    [InlineData(101)]
    [InlineData(5000)]
    public void Percent_Above_Hundred_Is_Clamped_Not_Thrown(decimal raw)
    {
        // Səhv Root sətri bütün aylıq ixracı bloklamamalıdır — kəsilir, atılmır.
        var policy = FineSharePolicy.From(raw);
        Assert.Equal(FineSharePolicy.MaxPercent, policy.OwnerSharePercent);
        // Kəsilmədən sonra da qalıq mənfi çıxmır.
        Assert.False(policy.RemainderOf(new Money(10m)).IsNegative);
    }

    [Fact]
    public void Zero_Fine_Produces_Zero_Split()
    {
        var policy = FineSharePolicy.From(70m);
        Assert.Equal(Money.Zero, policy.OwnerShareOf(Money.Zero));
        Assert.Equal(Money.Zero, policy.RemainderOf(Money.Zero));
    }

    [Fact]
    public void Status_Text_Shows_Both_Sides_Of_The_Split()
    {
        var status = FineSharePolicy.From(70m).StatusAz;
        Assert.Contains("70", status);
        Assert.Contains("30", status);   // qalıq faizi də göstərilir
    }
}
