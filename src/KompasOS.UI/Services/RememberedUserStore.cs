using System;
using System.IO;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Sonuncu daxil olmuş İSTİFADƏÇİ ADINI yadda saxlayır — «Yadda saxla» qutucuğu üçün.
///
/// <para>
/// <b>PAROL SAXLANILMIR.</b> Qutucuq yalnız adı xatırlayır; parol hər dəfə yazılır.
/// Bu, qəsdən belədir: mağaza kompüteri paylaşılan maşındır və orada saxlanılan parol
/// (hətta şifrəli olsa da) həmin maşına çıxışı olan hər kəsə hesabı açardı. Ad isə sirr
/// deyil — o, onsuz da ekranda görünür.
/// </para>
///
/// <para>
/// <b>Niyə <c>%APPDATA%</c>, <c>%PROGRAMDATA%</c> deyil:</b> `%PROGRAMDATA%` maşın
/// üzrə ortaqdır — bir Windows istifadəçisinin adı digərinin giriş ekranında görünərdi.
/// `%APPDATA%` isə Windows profilinə bağlıdır, yəni «mənim kompüterim, mənim adım».
/// </para>
///
/// <para>
/// <b>Uğursuzluq giriş axınını DAYANDIRMIR.</b> Fayl oxunmasa/yazılmasa ad sadəcə
/// xatırlanmır — bu, rahatlıq funksiyasıdır, təhlükəsizlik qapısı deyil. Diskin dolu
/// olması və ya icazə problemi istifadəçini proqramdan kənarda qoymamalıdır.
/// </para>
/// </summary>
public sealed class RememberedUserStore
{
    /// <summary>
    /// Ad üçün ağlabatan yuxarı hədd. Zədələnmiş/uydurulmuş fayl giriş sahəsinə
    /// meqabaytlarla mətn tökməsin — `TextBox` onu render etməyə çalışar və ekran donar.
    /// </summary>
    private const int MaxUsernameLength = 128;

    private readonly ILogger<RememberedUserStore> _log;
    private readonly string _path;

    public RememberedUserStore(ILogger<RememberedUserStore> log)
        : this(log, DefaultPath())
    {
    }

    /// <summary>Test seam — yol birbaşa verilir.</summary>
    internal RememberedUserStore(ILogger<RememberedUserStore> log, string path)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    private static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "KompasOS", "remembered-user.txt");

    /// <summary>Yadda saxlanmış ad; yoxdursa və ya oxunmasa <c>null</c>.</summary>
    public string? Read()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var raw = File.ReadAllText(_path).Trim();
            if (raw.Length == 0 || raw.Length > MaxUsernameLength) return null;

            // Yeni sətir/idarəetmə simvolu olan dəyər fayl zədələnməsidir — qəbul etmirik.
            foreach (var ch in raw)
                if (char.IsControl(ch)) return null;

            return raw;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "REMEMBERED_USER_READ_FAILED — ad xatırlanmayacaq.");
            return null;
        }
    }

    /// <summary>Adı yazır. Boş ad verilsə yadda saxlanan dəyər SİLİNİR.</summary>
    public void Save(string? username)
    {
        var cleaned = (username ?? string.Empty).Trim();
        if (cleaned.Length == 0 || cleaned.Length > MaxUsernameLength)
        {
            Clear();
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_path, cleaned);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "REMEMBERED_USER_SAVE_FAILED — ad xatırlanmayacaq.");
        }
    }

    /// <summary>«Yadda saxla» söndürüləndə çağırılır.</summary>
    public void Clear()
    {
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "REMEMBERED_USER_CLEAR_FAILED.");
        }
    }
}
