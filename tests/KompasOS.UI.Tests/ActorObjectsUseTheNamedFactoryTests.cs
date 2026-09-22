using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// SƏLAHİYYƏT AKTORU ADLANDIRILMIŞ FABRİKA İLƏ QURULUR.
///
/// <para>
/// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> «Vəzifə dəyişdirmədə error verir».
/// Səbəb hədəf işçi DEYİLDİ: UI səlahiyyət yoxlamasına aktor ötürmək üçün
/// <c>new Employee(…)</c> ilə süni obyekt qururdu, konstruktor isə «ən azı bir
/// autentifikasiya vasitəsi» tələb edir — ya PIN, ya da <b>istifadəçi adı + şifrə</b>.
/// </para>
///
/// <para>
/// Yeddi çağırış yerindən beşi təsadüfən <c>hasPin: true</c> yazıb keçirdi; İKİSİ
/// <c>hasPassword: true</c> yazmışdı və istifadəçi adı vermirdi — onlar HƏR DƏFƏ
/// istisna atırdı. Yəni <c>UserManagementViewModel</c> (işçi yaratma, PIN/şifrə
/// sıfırlama, vəzifə dəyişmə, deaktivasiya) və <c>EmployeeProfileViewModel</c>
/// ekranlarının BÜTÖV yazma tərəfi ölü idi.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı.</b> Qüsur tip sistemi ilə tutulmur — hər iki bayraq
/// <c>bool</c>-dur və kompilyator susur. Səhv yalnız işləmə vaxtında, özü də tamamilə
/// yanlış ünvana işarə edən mesajla üzə çıxır.
/// </para>
/// </summary>
public class ActorObjectsUseTheNamedFactoryTests
{
    /// <summary>Fabrika etibarlı aktor qaytarır — kimlik və vəzifə qorunur.</summary>
    [Fact]
    public void The_factory_produces_a_usable_actor()
    {
        var actorId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var actor = Employee.ForAuthorization(actorId, tenantId, Position.CreateSystemRole(SystemRole.Ceo));

        Assert.Equal(actorId, actor.Id);
        Assert.Equal(tenantId, actor.TenantId);
        Assert.Equal(SystemRole.Ceo, actor.Position.EffectiveSystemRole);
    }

    /// <summary>
    /// HƏR sistem rolu üçün işləyir. Əvvəlki naxışda rol seçimi bayraq seçimindən asılı
    /// deyildi, lakin qapı gələcəkdə rola bağlı şərt yaransa onu da tutur.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    [InlineData(SystemRole.Seller)]
    public void Every_system_role_can_be_an_actor(SystemRole role)
    {
        var actor = Employee.ForAuthorization(Guid.NewGuid(), Guid.NewGuid(), Position.CreateSystemRole(role));

        Assert.Equal(role, actor.Position.EffectiveSystemRole);
    }

    /// <summary>
    /// UI QATI ARTIQ ÖZÜ QURMUR. Bir dənə <c>new Employee(</c> qalsa, növbəti dəfə yenə
    /// <c>hasPassword</c> seçilə bilər və həmin ekran sükutla ölər.
    /// </summary>
    [Fact]
    public void No_ui_file_constructs_an_employee_directly()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in SourceFiles())
        {
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));
            scanned++;

            foreach (Match m in Regex.Matches(text, @"new\s+Employee\s*\("))
                offenders.Add($"{Path.GetFileName(file)}:{LineOf(text, m.Index)}");
        }

        Assert.True(offenders.Count == 0,
            "UI qatı `new Employee(…)` ilə aktor qurur. Konstruktor «ən azı bir "
            + "autentifikasiya vasitəsi» tələb edir və səhv bayraq seçimi ekranın yazma "
            + "tərəfini SÜKUTLA öldürür. `Employee.ForAuthorization(...)` işlədin:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct()));

        Assert.True(scanned >= 100, $"Yalnız {scanned} fayl oxundu — axtarış sınmış ola bilər.");
    }

    private static IEnumerable<string> SourceFiles()
    {
        var root = Path.Combine(RepoRoot(), "src", "KompasOS.UI");
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            yield return file;
        }
    }

    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
