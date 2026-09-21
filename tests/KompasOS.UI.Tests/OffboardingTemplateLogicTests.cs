using System.Linq;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.UI.ViewModels.Offboarding;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// İŞDƏN ÇIXMA ŞABLONU — HR prosesinin tərifi, kod detalı deyil.
///
/// <para>
/// Bu testlər şablonun MƏZMUNUNU deyil, QAYDASINI kilidləyir: pul və ya təhlükəsizlik
/// riski yaradan bənd bloklayıcı olmalıdır. Bənd mətnini dəyişmək sərbəstdir; qaydanı
/// pozmaq isə sükutla baş verməməlidir.
/// </para>
/// </summary>
public class OffboardingTemplateLogicTests
{
    /// <summary>
    /// <b>Sistem girişinin bağlanması şablonda VAR və bloklayıcıdır.</b>
    ///
    /// <para>
    /// Bu bənd əvvəl ÜMUMİYYƏTLƏ yox idi. İşdən çıxmış işçinin hesabı, PIN-i və 1C/POS
    /// girişi açıq qalırsa, kassa açarını geri almaq heç nəyi həll etmir — şəbəkəyə giriş
    /// davam edir. Offboarding-in ən kritik bəndi budur.
    /// </para>
    /// </summary>
    [Fact]
    public void Revoking_system_access_is_present_and_blocking()
    {
        var item = OffboardingViewModel.DefaultTemplate
            .FirstOrDefault(t => t.Text.Contains("Sistem girişi", System.StringComparison.Ordinal));

        Assert.False(item == default, "Şablonda «sistem girişi bağlandı» bəndi yoxdur.");
        Assert.True(item.Blocking, "Sistem girişinin bağlanması bloklayıcı olmalıdır.");
    }

    /// <summary>
    /// Pula toxunan hər bənd bloklayıcıdır: hesablaşma bağlanmadan proses bitsə, məbləğ
    /// sonradan «kimsəsiz» qalır və heç bir ekranda görünmür.
    /// </summary>
    [Fact]
    public void Every_settlement_item_is_blocking()
    {
        var open = OffboardingViewModel.DefaultTemplate
            .Where(t => t.Category == ChecklistItemCategory.Settlement && !t.Blocking)
            .Select(t => t.Text)
            .ToList();

        Assert.True(open.Count == 0,
            "Hesablaşma bəndi bloklayıcı deyil: " + string.Join(", ", open));
    }

    /// <summary>
    /// İstifadə olunmamış məzuniyyət kompensasiyası AYRICA bənddir.
    ///
    /// <para>
    /// «Son əməkhaqqı» onu əhatə etmir — ayrıca hesablanan və xitam zamanı ödənilməli olan
    /// məbləğdir. Bir bənddə birləşdirilsəydi, «əməkhaqqı ödənildi» ticki kompensasiyanın
    /// ödənilib-ödənilmədiyini gizlədərdi.
    /// </para>
    /// </summary>
    [Fact]
    public void Unused_leave_compensation_is_its_own_blocking_item()
    {
        var item = OffboardingViewModel.DefaultTemplate
            .FirstOrDefault(t => t.Text.Contains("məzuniyyət kompensasiyası", System.StringComparison.Ordinal));

        Assert.False(item == default, "Məzuniyyət kompensasiyası bəndi yoxdur.");
        Assert.True(item.Blocking, "Məzuniyyət kompensasiyası bloklayıcı olmalıdır.");
    }

    /// <summary>
    /// Çıxış müsahibəsi bloklayıcı DEYİL — işçi ondan imtina edə bilər və bu, avadanlığın
    /// geri alınmasını və hesablaşmanı gözlətməməlidir.
    /// </summary>
    [Fact]
    public void The_exit_interview_never_blocks_completion()
    {
        var item = OffboardingViewModel.DefaultTemplate
            .First(t => t.Text.Contains("Çıxış müsahibəsi", System.StringComparison.Ordinal));

        Assert.False(item.Blocking);
    }

    /// <summary>
    /// İnterfeys dili YALNIZ Azərbaycan dilidir (CLAUDE.md). Şablonda kiril hərfi qalmışdı
    /// («Форма/geyim») — Python versiyasından köçmüş qalıq.
    /// </summary>
    [Fact]
    public void No_template_text_contains_cyrillic_letters()
    {
        var offenders = OffboardingViewModel.DefaultTemplate
            .Where(t => t.Text.Any(ch => ch >= 'Ѐ' && ch <= 'ӿ'))
            .Select(t => t.Text)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Şablon mətnində kiril hərfi var: " + string.Join(", ", offenders));
    }

    /// <summary>
    /// Sıra mənalıdır: təhlükəsizlik → avadanlıq → hesablaşma → sənəd/müsahibə.
    /// Bəndlər ekranda <c>position_no</c> ilə göstərilir və o, massivin sırasından gəlir.
    /// </summary>
    [Fact]
    public void Security_comes_first_and_the_interview_last()
    {
        var first = OffboardingViewModel.DefaultTemplate[0];
        var last = OffboardingViewModel.DefaultTemplate[^1];

        Assert.Contains("Sistem girişi", first.Text, System.StringComparison.Ordinal);
        Assert.Equal(ChecklistItemCategory.ExitInterview, last.Category);
    }

    /// <summary>
    /// Şablon bəndi domenin minimum uzunluq qaydasını keçir — əks halda checklist
    /// yaradılışı istisna ilə dayanardı və səbəb yalnız jurnalda görünərdi.
    /// </summary>
    [Fact]
    public void Every_template_text_satisfies_the_domain_minimum_length()
    {
        Assert.All(OffboardingViewModel.DefaultTemplate,
            t => Assert.True(t.Text.Trim().Length >= OffboardingChecklistItem.MinItemTextLength, t.Text));
    }
}
