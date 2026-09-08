using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR QAPISI — dəstək anbarı bağlantını HƏMİŞƏ <c>OpenScopedAsync</c> ilə açır.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseSupportTicketRepository</c> <c>TenantScopedRepositoryBase</c>-dən
/// törəmirdi və DOQQUZ çağırış yerinin hamısı <c>OpenConnectionAsync</c> işlədirdi. Yalnız
/// <c>OpenScopedAsync</c> <c>app.tenant_id</c> / <c>app.is_master</c> / <c>app.user_id</c>
/// GUC-larını qurur, ona görə GUC HEÇ VAXT yazılmırdı.
/// </para>
///
/// <para>
/// <b>Nəticəsi (yalnız düzgün rollu bazada):</b> <c>current_tenant_id()</c> NULL qaytarır,
/// <c>USING (tenant_id = NULL)</c> NULL verir → oxu SIFIR sətir; <c>WITH CHECK</c> də NULL
/// → hər INSERT rədd olunur. Yəni dəstək modulu istehsalatda tamamilə ölü olardı.
/// </para>
///
/// <para>
/// <b>Niyə heç bir test bunu tutmadı:</b> geliştirmə DSN-i sxem sahibi rolu ilə qoşulur və
/// RLS sahib rola tətbiq OLUNMUR — yəni lokalda hər şey işləyirdi. Belə qüsurlar yalnız
/// istehsalatda görünür, ona görə qapı MƏTN səviyyəsində qoyulur: bağlantısız işləyir və
/// hər CI qaçışında yoxlanılır.
/// </para>
/// </summary>
public class SupportRepositoryUsesScopedConnectionTests
{
    /// <summary>
    /// Dəstək məlumatına toxunan və RLS altında olan siniflər. Yeni belə sinif əlavə edən
    /// adam onu bura da yazmalıdır — siyahı qəsdən ƏL İLƏ saxlanılır ki, əlavə etmək
    /// şüurlu qərar olsun.
    /// </summary>
    private static readonly (string File, string Class)[] Scanned =
    {
        ("src/KompasOS.Infrastructure/Database/SupabaseWave3Repositories.cs", "SupabaseSupportTicketRepository"),
        ("src/KompasOS.Infrastructure/Database/SupabaseWave3Repositories.cs", "SupabaseSupportThrottleRepository"),
        ("src/KompasOS.Infrastructure/Database/SupabaseChatArchiveSource.cs", "SupabaseChatArchiveSource"),
        ("src/KompasOS.Infrastructure/Database/SupabaseBranchConversationSource.cs", "SupabaseBranchConversationSource"),
        ("src/KompasOS.Infrastructure/Database/SupabaseSupportSenderProfileSource.cs", "SupabaseSupportSenderProfileSource"),
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>Sinif gövdəsini növbəti top-level <c>public sealed class</c>-a qədər kəsir.</summary>
    private static string ClassBody(string file, string className)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), file), Encoding.UTF8);
        var marker = $"class {className} ";
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"«{className}» {file} faylında tapılmadı — siyahı köhnəlib.");

        var next = text.IndexOf("\npublic sealed class ", start + marker.Length, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }

    [Fact]
    public void Destek_anbarlari_scope_suz_baglanti_ACMIR()
    {
        var offenders = new List<string>();

        foreach (var (file, className) in Scanned)
        {
            var body = ClassBody(file, className);
            var raw = Regex.Matches(body, @"\bOpenConnectionAsync\s*\(").Count;
            if (raw > 0)
                offenders.Add($"{className} → {raw} ədəd `OpenConnectionAsync`");
        }

        Assert.True(offenders.Count == 0,
            "Bu siniflər bağlantını GUC-suz açır — düzgün rollu bazada RLS sıfır sətir "
            + "qaytaracaq və yazılar rədd olunacaq:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Destek_anbarlari_HEQIQETEN_scope_isledir()
    {
        // Yalnız «OpenConnectionAsync yoxdur» yoxlaması kifayət DEYİL: sinif ümumiyyətlə
        // bağlantı açmasa da keçərdi. Müsbət tərəf də tələb olunur.
        var missing = new List<string>();

        foreach (var (file, className) in Scanned)
        {
            var body = ClassBody(file, className);
            if (!body.Contains("OpenScopedAsync", StringComparison.Ordinal))
                missing.Add(className);
        }

        Assert.True(missing.Count == 0,
            "Bu siniflərdə heç bir `OpenScopedAsync` yoxdur — skan mənasızlaşıb: "
            + string.Join(", ", missing));
    }

    [Fact]
    public void Bilet_anbari_tenant_scope_bazasindan_toremelidir()
    {
        // `TenantScopedRepositoryBase` scope-un NULL/uyğunsuz olmadığını yoxlayan
        // `AssertTenantScope`-u verir. Onsuz hər metod öz yoxlamasını yazmalı olardı və
        // biri unudulan kimi qapı açılardı.
        var body = ClassBody(
            "src/KompasOS.Infrastructure/Database/SupabaseWave3Repositories.cs",
            "SupabaseSupportTicketRepository");

        Assert.Contains("TenantScopedRepositoryBase", body, StringComparison.Ordinal);
    }
}
