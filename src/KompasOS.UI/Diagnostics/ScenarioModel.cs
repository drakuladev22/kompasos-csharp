using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// İŞ GÜNÜ SSENARİSİ — nəticə modeli və hesabat.
///
/// <para>
/// <b>Niyə bu var.</b> Statik audit (bağlantı skanı, ölü düymə axtarışı) yalnız «ekran
/// açılırmı, düymə bağlıdırmı» sualına cavab verir. Sahibin sualı başqadır: <b>real iş
/// yerində, real rollarla, real bazada NƏ İŞLƏYİR, NƏ İŞLƏMİR.</b> Onu yalnız əməliyyatı
/// HƏQİQƏTƏN icra etməklə bilmək olar.
/// </para>
///
/// <para>
/// <b>Gözlənti addımın bir hissəsidir.</b> «Mağaza Meneceri cərimə kəsə bilmir» — bu,
/// qüsur DEYİL, vəzifə ayrılığı zəmanətidir (CLAUDE.md §5). Ona görə hər addım nəyi
/// gözlədiyini deyir: icazə verilməsi də, RƏDD EDİLMƏSİ də «uğur» ola bilər. Yalnız
/// gözləntinin POZULMASI tapıntıdır.
/// </para>
/// </summary>
public enum Expect
{
    /// <summary>Əməliyyat baş tutmalıdır.</summary>
    Succeeds,

    /// <summary>
    /// Əməliyyat İCAZƏ ilə rədd edilməlidir. Keçməsi — təhlükəsizlik tapıntısıdır.
    /// </summary>
    Denied,

    /// <summary>
    /// Əməliyyat BİZNES QAYDASI ilə rədd edilməlidir (məs. fasilə soyuma müddəti).
    /// İcazə rəddindən ayrılır, çünki ikisi tamam fərqli qapılardır.
    /// </summary>
    Rejected,
}

/// <summary>Bir addımın nəticəsi.</summary>
public enum StepOutcome
{
    /// <summary>Gözləndiyi kimi.</summary>
    Passed,

    /// <summary>Gözlənilməyən nəticə — TAPINTI.</summary>
    Failed,

    /// <summary>Əvvəlki addım alınmadığı üçün icra edilə bilmədi.</summary>
    Skipped,

    /// <summary>
    /// İCAZƏ ÇATMADI — bu, TAPINTI DEYİL.
    ///
    /// <para>
    /// Oxu keçidi hər use-case-in hər oxu metodunu HƏR rolla çağırır. Rolun icazəsi
    /// olmayan yol təbii olaraq rədd olunur və bu, düzgün davranışdır. Əvvəl belə hallar
    /// «tapıntı» sayılırdı və siyahının yarısını doldururdu — nəticədə ƏSL nasazlıqlar
    /// (SQL xətası, boş referens, ilişmə) görünməz olurdu.
    /// </para>
    ///
    /// <para>
    /// Ayrıca kateqoriya olaraq bunlar ROL SƏRHƏDİ XƏRİTƏSİNİ verir: «bu rol bunu görə
    /// bilir, bunu yox» — sahibin soruşduğu şey məhz budur.
    /// </para>
    /// </summary>
    Denied,
}

/// <param name="Role">Hansı rolun gözü ilə icra olunur.</param>
/// <param name="Area">Biznes sahəsi — hesabat bununla qruplaşır.</param>
/// <param name="Name">Addımın adı, istifadəçi dilində.</param>
/// <param name="Expectation">Nə gözlənilir.</param>
public sealed record StepResult(
    string Role,
    string Area,
    string Name,
    Expect Expectation,
    StepOutcome Outcome,
    string Detail,
    TimeSpan Elapsed);

/// <summary>Bütün qaçışın nəticəsi + hesabat qurucusu.</summary>
public sealed class ScenarioReport
{
    private readonly List<StepResult> _steps = new();
    private readonly List<string> _notes = new();

    /// <summary>Hesabatın «ən yavaş» siyahısına düşmə həddi — ölçü aləti sərhədidir, biznes limiti deyil.</summary>
    public static readonly TimeSpan SlowStepThreshold = TimeSpan.FromSeconds(3);

    public IReadOnlyList<StepResult> Steps => _steps;

    public void Add(StepResult step) => _steps.Add(step);

    /// <summary>Addım olmayan müşahidə (məs. «bu tenant-da 130 parametr əskikdir»).</summary>
    public void Note(string note) => _notes.Add(note);

    public int Passed => _steps.Count(s => s.Outcome == StepOutcome.Passed);
    public int Failed => _steps.Count(s => s.Outcome == StepOutcome.Failed);
    public int Skipped => _steps.Count(s => s.Outcome == StepOutcome.Skipped);
    public int Denied => _steps.Count(s => s.Outcome == StepOutcome.Denied);

    public string Build()
    {
        var sb = new StringBuilder();
        sb.AppendLine("İŞ GÜNÜ SSENARİSİ — NƏTİCƏ");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine(CultureInfo.InvariantCulture, $"Tarix   : {DateTimeOffset.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Addım   : {_steps.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Keçdi   : {Passed}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TAPINTI : {Failed}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Atlandı : {Skipped}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"İcazəsiz: {Denied}  (tapıntı deyil — rol sərhədi)");
        sb.AppendLine();

        if (_notes.Count > 0)
        {
            sb.AppendLine("MÜŞAHİDƏLƏR");
            sb.AppendLine(new string('-', 78));
            foreach (var note in _notes) sb.AppendLine("  • " + note);
            sb.AppendLine();
        }

        if (Failed > 0)
        {
            sb.AppendLine("TAPINTILAR — gözlənti pozulan addımlar");
            sb.AppendLine(new string('-', 78));
            foreach (var step in _steps.Where(s => s.Outcome == StepOutcome.Failed))
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"[{step.Role}] {step.Area} → {step.Name}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"    gözlənti : {Describe(step.Expectation)}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"    nəticə   : {step.Detail}");
                sb.AppendLine();
            }
        }

        // Ən yavaş addımlar: «işləyir» ilə «istifadə oluna bilir» fərqli suallardır. Pooler üzərində
        // 8 saniyəlik düymə real kassada işləməyən düymədir, halbuki nəticə sütununda «OK» görünür.
        // Vaxt aşımına düşən addım da burada görünür, yəni hansı əməliyyatın sərhədə nə qədər
        // yaxın olduğu bir baxışda oxunur.
        var slowest = _steps.Where(s => s.Elapsed >= SlowStepThreshold)
            .OrderByDescending(s => s.Elapsed).Take(15).ToList();
        if (slowest.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"ƏN YAVAŞ ADDIMLAR (≥ {SlowStepThreshold.TotalSeconds:0} s)");
            sb.AppendLine(new string('-', 78));
            foreach (var step in slowest)
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"  {step.Elapsed.TotalSeconds,5:0.0} s  [{step.Role}] {step.Area} → {step.Name}");
            sb.AppendLine();
        }

        sb.AppendLine("TAM SİYAHI — rol üzrə");
        sb.AppendLine(new string('-', 78));

        foreach (var byRole in _steps.GroupBy(s => s.Role))
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"### {byRole.Key}  ({byRole.Count(s => s.Outcome == StepOutcome.Passed)}/{byRole.Count()})");

            foreach (var byArea in byRole.GroupBy(s => s.Area))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {byArea.Key}");
                foreach (var step in byArea)
                {
                    var mark = step.Outcome switch
                    {
                        StepOutcome.Passed => "  OK  ",
                        StepOutcome.Failed => "TAPINTI",
                        StepOutcome.Denied => "icazəsiz",
                        _ => " atl. ",
                    };
                    sb.AppendLine(CultureInfo.InvariantCulture,
                        $"    [{mark}] {step.Name} — {step.Detail}");
                }
            }
        }

        return sb.ToString();
    }

    private static string Describe(Expect expectation) => expectation switch
    {
        Expect.Succeeds => "baş tutmalı idi",
        Expect.Denied => "İCAZƏ ilə rədd edilməli idi",
        _ => "biznes qaydası ilə rədd edilməli idi",
    };
}

/// <summary>Bir addımın icrası — gözlənti ilə birlikdə.</summary>
public sealed class ScenarioStep
{
    public required string Role { get; init; }
    public required string Area { get; init; }
    public required string Name { get; init; }
    public Expect Expectation { get; init; } = Expect.Succeeds;

    /// <summary>
    /// İcra. Qaytardığı mətn hesabata düşür — «nə oldu» sualının cavabı olmalıdır
    /// (məs. «3 sətir», «cərimə 18.00 AZN»), sadəcə «OK» yox.
    /// </summary>
    public required Func<Task<string>> Run { get; init; }

    /// <summary>
    /// <c>true</c> — icazə rəddi TAPINTI SAYILMIR, <see cref="StepOutcome.Denied"/> kimi
    /// qeyd olunur. Oxu keçidi belədir: hər metod HƏR rolla çağırılır və rolun çatmayan
    /// icazəsi düzgün davranışdır, qüsur deyil.
    /// </summary>
    public bool DenialIsExpectedOutcome { get; init; }

    /// <summary>
    /// Bu addımın vaxt həddi; <c>null</c> — runner-in defoltu (10 s). Ehtiyat nüsxə kimi
    /// həqiqətən uzun əməliyyatlar üçündür: 10 s-də kəsilsəydi hesabat «cavab vermədi» deyərdi,
    /// halbuki 100+ cədvəlin ixracı normal olaraq bundan uzun çəkir.
    /// </summary>
    public TimeSpan? Timeout { get; init; }
}
