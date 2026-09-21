using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// ROL ADLARI — «vəzifə kodu yazıram, dropdown olsun».
///
/// <para>
/// <b>Nə sınmışdı:</b> ekranlar rolu <c>Role.ToString()</c> ilə yazırdı, yəni istifadəçi
/// tam azərbaycanca proqramda <c>HrAdmin</c>, <c>StoreManager</c>, <c>CameraOperator</c>
/// görürdü. «Vəzifə dəyişdir» dialoqu isə həmin C# enum adını ƏL İLƏ yazdırırdı —
/// bir hərf səhvi «Rol tanınmadı» verirdi.
/// </para>
///
/// <para>
/// Bu sinif indi bütün rol etiketlərinin TƏK mənbəyidir. Əvvəl ən azı iki nüsxə vardı və
/// artıq sürüşmüşdülər: <c>WhatsNewViewModel</c> «Kamera Operatoru» yazırdı, kanonik
/// terminologiya isə «Kamera Nəzarətçisi»dir.
/// </para>
/// </summary>
public class RoleDisplayNameTests
{
    /// <summary>
    /// Hər rolun ekran adı var və heç biri C# enum adının özü DEYİL — əks halda düzəliş
    /// həmin rol üçün sadəcə işləməzdi və bunu yalnız istifadəçi görərdi.
    /// </summary>
    [Fact]
    public void Every_system_role_has_an_azerbaijani_label()
    {
        foreach (var role in Enum.GetValues<SystemRole>())
        {
            var label = RoleDisplayName.For(role);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.NotEqual(role.ToString(), label);
        }
    }

    /// <summary>Kanonik DB kodu tanınır — cədvəllər bu formadadır.</summary>
    [Theory]
    [InlineData("HR_ADMIN", SystemRole.HrAdmin)]
    [InlineData("MAGAZA_MENECERI", SystemRole.StoreManager)]
    [InlineData("KAMERA_NEZARETCISI", SystemRole.CameraOperator)]
    [InlineData("SATICI", SystemRole.Seller)]
    public void A_canonical_db_code_is_described_with_its_label(string code, SystemRole expected)
        => Assert.Equal(RoleDisplayName.For(expected), RoleDisplayName.Describe(code));

    /// <summary>
    /// İngiliscə alias da tanınır — bəzi legacy sətirlərdə <c>STORE_MANAGER</c> yazılıb
    /// (miqrasiya 009-da məhz bu sürüşmə olmuşdu).
    /// </summary>
    [Fact]
    public void A_legacy_english_alias_is_still_described()
        => Assert.Equal(
            RoleDisplayName.For(SystemRole.StoreManager),
            RoleDisplayName.Describe("STORE_MANAGER"));

    /// <summary>
    /// Enum ADI ilə saxlanan dəyər də tanınır (<c>executive_digest_configs.recipient_role</c>
    /// belədir) — əks halda o cədvəldə xam «HrAdmin» görünərdi.
    /// </summary>
    [Fact]
    public void A_value_stored_as_the_enum_name_is_described_too()
        => Assert.Equal(RoleDisplayName.For(SystemRole.HrAdmin), RoleDisplayName.Describe("HrAdmin"));

    /// <summary>
    /// Custom vəzifə kodu tanınmır — və İTMİR. Boş sətir qaytarsaydıq, cədvəldə vəzifə
    /// sütunu boş görünər və istifadəçi işçinin vəzifəsi olmadığını düşünərdi.
    /// </summary>
    [Fact]
    public void An_unknown_custom_code_is_returned_as_is()
        => Assert.Equal("KASSIR_SR", RoleDisplayName.Describe(" KASSIR_SR "));

    [Fact]
    public void An_empty_code_produces_readable_text()
        => Assert.Equal("(vəzifə təyin edilməyib)", RoleDisplayName.Describe(null));

    /// <summary>
    /// Açılan siyahı HƏMİŞƏ səlahiyyət azalan sırada gəlir. Sıra çağıranın verdiyi
    /// ardıcıllıqdan asılı olsaydı, eyni siyahı iki ekranda fərqli görünərdi.
    /// </summary>
    [Fact]
    public void Options_are_ordered_by_hierarchy_regardless_of_input_order()
    {
        var options = RoleDisplayName.OptionsFor(new[]
        {
            SystemRole.Seller, SystemRole.Admin, SystemRole.HrAdmin,
        });

        Assert.Equal(
            new[] { SystemRole.Admin, SystemRole.HrAdmin, SystemRole.Seller },
            options.Select(o => o.Role));
    }

    /// <summary>Siyahıdakı hər sətir öz etiketini gətirir — ekranda boş sətir olmur.</summary>
    [Fact]
    public void Every_option_carries_its_label()
    {
        var options = RoleDisplayName.OptionsFor(Enum.GetValues<SystemRole>());
        Assert.All(options, o => Assert.Equal(RoleDisplayName.For(o.Role), o.Label));
    }

    /// <summary>
    /// Hər rolun kanonik DB kodu var — açılan siyahılar açar kimi məhz onu işlədir
    /// (ləğv halını <c>null</c>-la ayırd etmək üçün). Kodu olmayan rol seçiciləri partladardı.
    /// </summary>
    [Fact]
    public void Every_role_has_a_canonical_code_for_use_as_a_dropdown_key()
    {
        foreach (var role in Enum.GetValues<SystemRole>())
        {
            var code = RoleCodeParser.ToDbCode(role);
            Assert.True(RoleCodeParser.TryParse(code, out var back));
            Assert.Equal(role, back);
        }
    }
}
