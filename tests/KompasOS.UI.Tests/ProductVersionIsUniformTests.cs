using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// MƏHSUL VERSİYASI BÜTÜN ASSEMBLY-LƏRDƏ EYNİDİR (canlı QA, 2026-10-03).
///
/// <para>
/// <b>Nə sınmışdı:</b> avtomatik yeniləmə cari versiyanı <c>KompasOS.Infrastructure</c>
/// assembly-sindən oxuyur (<c>AutoUpdateService.GetCurrentVersion</c>), versiya isə yalnız UI
/// layihəsində 1.1.0 idi — proqram özünü 1.0.0.0 sanırdı (jurnal: <c>auto_update … current=1.0.0.0</c>).
/// Yeniləmə açılanda 1.1.0 manifesti 1.1.0 quraşdırmaya hər yoxlamada «yenilik» kimi təkrar
/// endirilər, downgrade qoruması isə 1.0.x manifestini qəbul edərdi.
/// </para>
/// </summary>
public sealed class ProductVersionIsUniformTests
{
    [Fact]
    public void Every_product_assembly_carries_the_app_version()
    {
        var app = typeof(App).Assembly.GetName().Version;

        Assert.Equal(app, typeof(KompasOS.Infrastructure.Updates.AutoUpdateService).Assembly.GetName().Version);
        Assert.Equal(app, typeof(KompasOS.Core.Domain.Backup.BackupRecord).Assembly.GetName().Version);
    }
}
