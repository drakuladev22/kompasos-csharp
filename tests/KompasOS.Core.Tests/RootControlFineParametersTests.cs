using System;
using System.Linq;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.RootControl;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Root Control-un CƏRİMƏ parametrləri ilə <c>system_limits</c> açarları arasındakı
/// bağın qorunması.
///
/// <para>
/// <b>NİYƏ BU TEST VAR:</b> əvvəl bu kateqoriyada <c>late_fine_percentage</c>,
/// <c>max_monthly_fine_percentage</c> və <c>auto_fine_triggers</c> parametrləri vardı —
/// Root onları dəyişirdi, dəyər <c>system_limits</c>-ə yazılırdı, lakin HEÇ BİR KOD
/// oxumurdu (0 istifadə). Yəni operator cəriməni konfiqurasiya etdiyini düşünürdü,
/// praktikada heç nə baş vermirdi. Belə «ölü parametr» heç bir build xətası vermir —
/// yalnız bu cür test tutur.
/// </para>
/// </summary>
public class RootControlFineParametersTests
{
    [Fact]
    public void Every_Fine_Parameter_Maps_To_A_Real_System_Limit_Key()
    {
        foreach (var p in RootControlCatalog.ByCategory(RootParamCategory.Fines))
        {
            Assert.True(
                SystemLimitKeys.TryParse(p.Key, out _),
                $"«{p.Key}» Root parametrinin `SystemLimitKey` qarşılığı yoxdur — " +
                "dəyər DB-yə yazılacaq, lakin heç bir kod onu oxumayacaq (ölü parametr).");
        }
    }

    [Fact]
    public void Every_Fine_Parameter_Has_A_Default_Limit_Value()
    {
        foreach (var p in RootControlCatalog.ByCategory(RootParamCategory.Fines))
        {
            Assert.True(SystemLimitKeys.TryParse(p.Key, out var limitKey));
            Assert.NotNull(DefaultLimits.Get(limitKey));
        }
    }

    [Fact]
    public void Owner_Share_Percent_Is_Manageable_From_Root_Control()
    {
        // İstifadəçinin tələbi: «cərimənin faizi idarə oluna bilən olmalıdır».
        var p = RootControlCatalog.TryFind("FINE_OWNER_SHARE_PERCENT");

        Assert.NotNull(p);
        Assert.Equal(RootParamCategory.Fines, p!.Category);
        Assert.Equal(RootParamType.Decimal, p.Type);
        Assert.Equal("0", p.MinValue);
        Assert.Equal("100", p.MaxValue);   // 100%-dən çox pay qalığı mənfi edərdi
        Assert.Equal("FINE_OWNER_SHARE_PERCENT", SystemLimitKey.FineOwnerSharePercent.ToDbKey());
    }

    [Fact]
    public void Both_Lateness_Fine_Rates_Are_Manageable()
    {
        // İki gecikmə növü AYRICA idarə olunur — hər biri dərəcə + hadisə tavanı ilə.
        foreach (var key in new[]
                 {
                     "DELAY_FINE_RATE_PER_MINUTE", "DELAY_FINE_MAX_PER_INCIDENT",
                     "LATE_ARRIVAL_FINE_RATE_PER_MINUTE", "LATE_ARRIVAL_FINE_MAX_PER_INCIDENT",
                 })
        {
            var p = RootControlCatalog.TryFind(key);
            Assert.True(p is not null, $"«{key}» Root Control kataloqunda yoxdur.");
            Assert.Equal(RootParamType.Decimal, p!.Type);
            // Defolt 0 = SÖNDÜRÜLÜB (BR-002: təyin edilməmiş dərəcə ilə avtomatik pul
            // kəsmək hüquqi riskdir). Bu defolt qəsdəndir, dəyişdirilməməlidir.
            Assert.Equal(0m, decimal.Parse(p.DefaultRaw, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void The_Dead_Percentage_Parameters_Are_Not_Reintroduced()
    {
        foreach (var dead in new[] { "late_fine_percentage", "max_monthly_fine_percentage", "auto_fine_triggers" })
            Assert.Null(RootControlCatalog.TryFind(dead));
    }

    [Fact]
    public void TryFind_Is_Case_Insensitive_And_Null_Safe_For_Unknown_Keys()
    {
        // İnfrastruktur qatı bunu `value_type` sütununu doldurmaq üçün çağırır —
        // kataloqdan silinmiş, lakin DB-də qalmış köhnə açar yazını bloklamamalıdır.
        Assert.NotNull(RootControlCatalog.TryFind("fine_owner_share_percent"));
        Assert.Null(RootControlCatalog.TryFind("BELE_BIR_ACAR_YOXDUR"));
    }

    [Fact]
    public void Parameter_Keys_Are_Unique()
    {
        var duplicates = RootControlCatalog.All
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(duplicates.Count == 0,
            $"Təkrarlanan Root parametr açarı: {string.Join(", ", duplicates)} — " +
            "`TryFind` birincini qaytarar, ikincisi əlçatmaz qalar.");
    }
}
