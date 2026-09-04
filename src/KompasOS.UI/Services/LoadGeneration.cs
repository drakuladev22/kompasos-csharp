using System.Threading;

namespace KompasOS.UI.Services;

/// <summary>
/// Y-18 — «KÖHNƏLMİŞ NƏTİCƏ» yarışına qarşı nəsil sayğacı.
///
/// <para>
/// <b>Problem.</b> Filtr/seçim xassəsi dəyişəndə ViewModel-lər yükləməni «atəşlə-unut»
/// başladır. İstifadəçi «abc» yazanda üç yükləmə paralel gedir və onların bitmə sırası
/// ŞƏBƏKƏDƏN asılıdır. «a»-nın cavabı sonuncu çatsa, siyahı istifadəçinin ARTIQ görmədiyi
/// sorğunun nəticəsi ilə dolur — heç bir xəta görünmür. Rol/icazə redaktəsi bu halda SƏHV
/// işçiyə tətbiq olunur.
/// </para>
///
/// <para>
/// <b>Həll.</b> Hər yükləmə başlayanda sayğac artırılır və çağırış öz NÖMRƏSİNİ saxlayır.
/// Nəticə gələndə nömrə hələ də sonuncudursa yazılır, əks halda sükutla atılır. Naxış
/// <see cref="KompasOS.UI.ViewModels.Attendance.DailyAttendanceSheetViewModel"/>-də
/// yazılmışdı; burada TƏK nüsxəyə çıxarılıb ki, 12 ekranda bir-birindən fərqli təkrarlar
/// yaranmasın.
/// </para>
///
/// <para>
/// <b>İstifadə qaydası — sıra vacibdir:</b> əvvəlcə BÜTÜN <c>await</c>-lər, sonra
/// <see cref="LoadToken.IsStale"/> yoxlaması, sonra <c>Clear()</c> + doldurma. Əvvəl
/// <c>Clear()</c> edib sonra <c>await</c> etmək yarışı HƏLL ETMİR: iki yükləmə növbə ilə
/// təmizləyib növbə ilə doldurar və siyahıda DUBLİKAT sətirlər qalar.
/// </para>
///
/// <para>
/// Sayğac adətən yalnız UI thread-indən artırılır, lakin <see cref="Interlocked"/> /
/// <see cref="Volatile"/> qəsdən işlədilir: fon xidmətindən gələn yeniləmə də eyni
/// ViewModel-ə toxuna bilər və o halda kilidsiz oxu CLAUDE.md-nin qadağan etdiyi sinifdir.
/// </para>
/// </summary>
public sealed class LoadGeneration
{
    private int _current;

    /// <summary>Yeni yükləmə başladır və onun biletini qaytarır.</summary>
    public LoadToken Begin() => new(this, Interlocked.Increment(ref _current));

    private bool IsStale(int generation) => Volatile.Read(ref _current) != generation;

    /// <summary>Bir yükləmə çağırışının bileti — «mən hələ də sonuncuyam?» sualının cavabı.</summary>
    public readonly struct LoadToken
    {
        private readonly LoadGeneration? _owner;
        private readonly int _generation;

        internal LoadToken(LoadGeneration owner, int generation)
        {
            _owner = owner;
            _generation = generation;
        }

        /// <summary>
        /// Bu çağırışdan SONRA yeni yükləmə başlayıbsa <c>true</c> — nəticə köhnəlib və
        /// UI-a YAZILMAMALIDIR.
        /// </summary>
        public bool IsStale => _owner is null || _owner.IsStale(_generation);
    }
}
