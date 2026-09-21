using System;
using System.IO;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «YADDA SAXLA» — yalnız istifadəçi adı.
///
/// <para>
/// <b>Ən vacib zəmanət PAROLUN SAXLANMAMASIDIR.</b> Bu sinif ona ümumiyyətlə toxunmur —
/// API-də parol parametri YOXDUR, yəni səhvən saxlamaq mümkün deyil. Mağaza kompüteri
/// paylaşılan maşındır; orada saxlanılan parol (şifrəli olsa belə) həmin maşına çıxışı
/// olan hər kəsə hesabı açardı.
/// </para>
///
/// <para>
/// Qalan testlər zədələnmiş faylın giriş ekranını sındırmamasını yoxlayır: bu, rahatlıq
/// funksiyasıdır və heç bir halda proqramı dayandırmamalıdır.
/// </para>
/// </summary>
public sealed class RememberedUserStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public RememberedUserStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-remember-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "remembered-user.txt");
    }

    private RememberedUserStore New() =>
        new(NullLogger<RememberedUserStore>.Instance, _path);

    [Fact]
    public void Nothing_is_remembered_before_the_first_save()
        => Assert.Null(New().Read());

    [Fact]
    public void A_saved_username_comes_back()
    {
        New().Save("m.dev");
        Assert.Equal("m.dev", New().Read());
    }

    /// <summary>Ətraf boşluq istifadəçi səhvidir — saxlanılan dəyər təmiz olmalıdır.</summary>
    [Fact]
    public void Surrounding_whitespace_is_trimmed()
    {
        New().Save("   m.dev  ");
        Assert.Equal("m.dev", New().Read());
    }

    /// <summary>Qutucuq söndürüləndə iz qalmır.</summary>
    [Fact]
    public void Clearing_removes_the_remembered_name()
    {
        var store = New();
        store.Save("m.dev");
        store.Clear();
        Assert.Null(store.Read());
    }

    /// <summary>Boş ad yadda saxlamaq deyil, SİLMƏK deməkdir.</summary>
    [Fact]
    public void Saving_an_empty_name_clears_instead_of_storing_blank()
    {
        var store = New();
        store.Save("m.dev");
        store.Save("   ");
        Assert.Null(store.Read());
    }

    /// <summary>
    /// Zədələnmiş fayl İQNOR EDİLİR. İdarəetmə simvolu olan dəyər giriş sahəsinə
    /// yapışdırılsaydı, `TextBox` onu render etməyə çalışar və ekran qəribə görünərdi.
    /// </summary>
    [Fact]
    public void A_corrupted_file_is_ignored_rather_than_shown()
    {
        File.WriteAllText(_path, "m.dev\u0007\nikinci sətir");
        Assert.Null(New().Read());
    }

    /// <summary>
    /// Həddindən uzun dəyər rədd edilir — zədələnmiş fayl giriş sahəsinə meqabaytlarla
    /// mətn tökməməlidir.
    /// </summary>
    [Fact]
    public void An_absurdly_long_value_is_refused()
    {
        File.WriteAllText(_path, new string('a', 5000));
        Assert.Null(New().Read());
    }

    /// <summary>
    /// Yazıla bilməyən yol proqramı DAYANDIRMIR — funksiya sadəcə işləmir.
    /// Giriş axını fayl sistemindən asılı olmamalıdır.
    /// </summary>
    [Fact]
    public void An_unwritable_path_never_throws()
    {
        var bad = new RememberedUserStore(
            NullLogger<RememberedUserStore>.Instance,
            Path.Combine(_dir, "olmayan\0qovluq", "x.txt"));

        bad.Save("m.dev");          // istisna ATMAMALIDIR
        Assert.Null(bad.Read());
        bad.Clear();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* təmizlik */ }
    }
}
