using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-19 — <see cref="LeaveAllowancePolicy"/> (Python <c>LeaveAllowancePolicy</c> portu).
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> <c>LEAVE_ALLOWANCE_SOURCE</c> və
/// <c>LEAVE_ALLOWANCE_FIXED_MINUTES</c> açarları C#-da yalnız ad kimi mövcud idi — heç bir
/// kod onları oxumurdu. Güzəşt cərimə düsturundakı «istənilən» həddidir, ona görə bu,
/// birbaşa PUL məsələsidir: Root «güzəşt yoxdur» seçsə də köhnə kod İcazə Növünün
/// müddətini tətbiq etməyə davam edirdi.
/// </para>
/// </summary>
public class LeaveAllowancePolicyTests
{
    // ─────────────── üç mənbənin davranışı ───────────────

    /// <summary>Defolt: güzəşt İcazə Növünün öz müddətidir.</summary>
    [Fact]
    public void Leave_Type_Source_Uses_The_Types_Own_Minutes()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.LeaveType, fixedMinutes: 99);
        Assert.Equal(60, policy.Resolve(60));
    }

    /// <summary>Sabit mənbə İcazə Növünün müddətini ƏVƏZ EDİR.</summary>
    [Fact]
    public void Fixed_Source_Overrides_The_Leave_Type()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.Fixed, fixedMinutes: 15);
        Assert.Equal(15, policy.Resolve(60));
    }

    /// <summary>
    /// «Güzəşt yoxdur» — bu, K-19-un əsas halıdır: əvvəl Root bunu seçəndə heç nə dəyişmirdi.
    /// </summary>
    [Fact]
    public void None_Source_Removes_The_Allowance_Entirely()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.None, fixedMinutes: 30);
        Assert.Equal(0, policy.Resolve(120));
    }

    /// <summary>İcazə Növü seçilməyibsə güzəşt 0-dır (Python: <c>leave_type_minutes or 0</c>).</summary>
    [Fact]
    public void No_Leave_Type_Means_No_Allowance()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.LeaveType, fixedMinutes: 0);
        Assert.Equal(0, policy.Resolve(null));
    }

    /// <summary>Korlanmış kataloq sətri mənfi müddət saxlasa belə güzəşt mənfi olmur.</summary>
    [Fact]
    public void A_Negative_Leave_Type_Duration_Cannot_Produce_A_Negative_Allowance()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.LeaveType, fixedMinutes: 0);
        Assert.Equal(0, policy.Resolve(-30));
    }

    /// <summary>Mənfi sabit müddət cəriməni ARTIRARDI — 0-a sıxılır.</summary>
    [Fact]
    public void A_Negative_Fixed_Value_Is_Clamped()
    {
        var policy = LeaveAllowancePolicy.Create(LeaveAllowanceSource.Fixed, fixedMinutes: -10);
        Assert.Equal(0, policy.Resolve(60));
        Assert.Equal(0, policy.FixedMinutes);
    }

    // ─────────────── Root parametrlərindən qurulma ───────────────

    [Theory]
    [InlineData("LEAVE_TYPE", LeaveAllowanceSource.LeaveType)]
    [InlineData("FIXED", LeaveAllowanceSource.Fixed)]
    [InlineData("NONE", LeaveAllowanceSource.None)]
    [InlineData("  none  ", LeaveAllowanceSource.None)]
    [InlineData("None", LeaveAllowanceSource.None)]
    public void Source_Is_Parsed_Case_And_Whitespace_Insensitively(
        string raw, LeaveAllowanceSource expected)
    {
        Assert.Equal(expected, LeaveAllowancePolicy.FromRaw(raw, "0").Source);
    }

    /// <summary>
    /// <b>Yazı səhvi işçiyə cərimə yazmamalıdır.</b> Naməlum dəyər DEFOLTA düşür
    /// (İcazə Növünün müddəti), <c>NONE</c>-a yox — əks halda Root panelindəki bir hərf
    /// səhvi bütün işçilərin güzəştini sıfırlayardı.
    /// </summary>
    [Theory]
    [InlineData("SEHV_DEYER")]
    [InlineData("")]
    [InlineData(null)]
    public void An_Unknown_Source_Falls_Back_To_The_Default_Not_To_None(string? raw)
    {
        var policy = LeaveAllowancePolicy.FromRaw(raw, "0");

        Assert.Equal(LeaveAllowanceSource.LeaveType, policy.Source);
        Assert.Equal(45, policy.Resolve(45));
    }

    [Theory]
    [InlineData("20", 20)]
    [InlineData("0", 0)]
    [InlineData("-5", 0)]
    [InlineData("abc", 0)]
    [InlineData(null, 0)]
    public void Fixed_Minutes_Are_Parsed_Defensively(string? raw, int expected)
    {
        Assert.Equal(expected, LeaveAllowancePolicy.FromRaw("FIXED", raw).FixedMinutes);
    }

    /// <summary>Defolt siyasət Python <c>DEFAULT_LIMITS</c> ilə eynidir.</summary>
    [Fact]
    public void The_Default_Policy_Matches_The_Seeded_Limits()
    {
        var fromSeed = LeaveAllowancePolicy.FromRaw(
            DefaultLimits.Get(SystemLimitKey.LeaveAllowanceSource),
            DefaultLimits.Get(SystemLimitKey.LeaveAllowanceFixedMinutes));

        Assert.Equal(LeaveAllowancePolicy.Default.Source, fromSeed.Source);
        Assert.Equal(LeaveAllowancePolicy.Default.FixedMinutes, fromSeed.FixedMinutes);
        Assert.Equal(LeaveAllowanceSource.LeaveType, fromSeed.Source);
    }
}
