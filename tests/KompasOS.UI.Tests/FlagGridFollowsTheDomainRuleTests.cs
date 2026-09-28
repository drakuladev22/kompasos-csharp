using System;
using System.IO;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Flag matrisi pəncərəsi xananın açıq/bağlı olmasını DOMEN metodundan
/// (<c>Position.AllowsFlagChange</c>) götürməlidir — use-case də eyni metodu yoxlayır.
///
/// <para>
/// <b>Nə sınmışdı:</b> pəncərə sistem rolunu <c>!target.IsSystem</c> ilə BÜTÖVLÜKDƏ
/// kilidləyirdi, use-case isə sistem roluna istənilən flag-i yazırdı. İki ayrı qayda idi:
/// ekran «dəyişmək olmaz» deyirdi, domen isə hər şeyə icazə verirdi. İndi sahibin qərarı ilə
/// söhbət flag-ləri sistem rolunda da açılır — qayda tək yerdədir və pəncərə onu oxuyur.
/// </para>
///
/// <para>
/// Pəncərə <c>Window</c>-dur və yalnız STA + real <c>PositionManagementUseCase</c> ilə açılır;
/// qaydanın özü <c>RoleAdjustableChatFlagsTests</c>-də (Core) yoxlanır. Burada yalnız
/// pəncərənin ona BAĞLI olduğu qorunur.
/// </para>
/// </summary>
public class FlagGridFollowsTheDomainRuleTests
{
    [Fact]
    public void Flag_cells_and_save_button_are_driven_by_AllowsFlagChange()
    {
        var src = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "KompasOS.UI", "Views", "Positions", "FlagGridWindow.xaml.cs"));

        Assert.Contains("var editable = target.AllowsFlagChange(desc.Permission);", src);
        Assert.Contains("SaveButton.IsEnabled = anyEditable;", src);
        Assert.DoesNotContain("SaveButton.IsEnabled = !isSystem", src);
        Assert.DoesNotContain("isEditableRole", src);
    }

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
