using System;
using KompasOS.Core.Domain.ValueObjects;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC — <see cref="Money"/> value object-inin invariantları.
/// <para>
/// Bu VO <c>FineCalculationUseCase</c> və sonrakı payroll axınında pul dəyərinin
/// TƏK yerdə DB NUMERIC(10,2) limitini və AwayFromZero yuvarlaqlaşdırmasını təmin edir.
/// Testlər bu iki invariantı və value semantics-i qoruyur.
/// </para>
/// </summary>
public class MoneyTests
{
    [Fact]
    public void Constructor_Rounds_HalfUp_AwayFromZero()
    {
        // 61.525 → 61.53 (mühasibatlıq konvensiyası; banker rounding istifadə OLUNMUR).
        Assert.Equal(61.53m, new Money(61.525m).Amount);
        // Mənfi tərəfdə də sıfırdan uzaqlaşdırır: -0.125 → -0.13
        Assert.Equal(-0.13m, new Money(-0.125m).Amount);
    }

    [Fact]
    public void Constructor_Rejects_Amounts_Beyond_DbLimit()
    {
        // DB NUMERIC(10, 2) → 99_999_999.99 AZN.
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(100_000_000m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(-100_000_000m));
    }

    [Fact]
    public void Zero_And_FromMinorUnits_Roundtrip()
    {
        Assert.True(Money.Zero.IsZero);
        Assert.Equal(new Money(12.34m), Money.FromMinorUnits(1234));
        Assert.Equal(new Money(-0.05m), Money.FromMinorUnits(-5));
    }

    [Fact]
    public void Arithmetic_Preserves_Rounding_Invariant()
    {
        var a = new Money(1.005m);           // AwayFromZero → 1.01
        var b = new Money(0.994m);           // AwayFromZero → 0.99
        Assert.Equal(new Money(2.00m), a + b);
        Assert.Equal(new Money(0.02m), a - b);
        Assert.Equal(new Money(2.02m), a * 2m);
    }

    [Fact]
    public void Comparison_And_Equality_Work()
    {
        Assert.True(new Money(1.00m) == new Money(1.001m));  // hər ikisi 1.00-ə yuvarlanır
        Assert.True(new Money(1.00m) < new Money(1.02m));
        Assert.Equal(0, new Money(1m).CompareTo(new Money(1m)));
    }

    [Fact]
    public void TryParse_Rejects_Beyond_Limit_And_Bad_Input()
    {
        Assert.False(Money.TryParse(null, out _));
        Assert.False(Money.TryParse("   ", out _));
        Assert.False(Money.TryParse("abc", out _));
        Assert.False(Money.TryParse("100000000", out _));
        Assert.True(Money.TryParse("42.50", out var v));
        Assert.Equal(new Money(42.50m), v);
    }

    [Fact]
    public void ToDbString_Uses_InvariantCulture_TwoDigits()
    {
        // DB-də NUMERIC(10, 2) yazısı üçün sabit format.
        Assert.Equal("42.50", new Money(42.5m).ToDbString());
        Assert.Equal("-1.20", new Money(-1.2m).ToDbString());
    }
}
