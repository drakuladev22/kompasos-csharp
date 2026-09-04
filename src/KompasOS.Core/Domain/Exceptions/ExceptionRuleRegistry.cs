using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Exceptions;

/// <summary>
/// FAZA 6 / Y-34 — bir qaydanın TAPINTISI (hələ yazılmamış istisna namizədi).
/// </summary>
/// <param name="EmployeeId">Tapıntının aid olduğu işçi.</param>
/// <param name="StoreId">Filial.</param>
/// <param name="Detail">İnsan oxuyan izah — inbox-da göstərilən mətn.</param>
/// <param name="Severity">Ciddilik. Bildiriş həddi (<c>EXCEPTION_NOTIFY_MIN_SEVERITY</c>) bununla müqayisə olunur.</param>
/// <param name="DedupeKey">
/// Təkrarı bloklayan açar. <b>Boş buraxmaq olar, lakin ARZUOLUNMAZDIR:</b> planlaşdırılmış
/// aşkarlama eyni tapıntını hər gecə görəcək və açarsız hər dəfə YENİ sətir yaranacaq —
/// inbox bir neçə günə oxunmaz hala düşər.
/// </param>
/// <param name="Context">Struktur kontekst (sətir id-ləri, ölçülər) — araşdırma üçün.</param>
public sealed record ExceptionFinding(
    Guid EmployeeId,
    Guid StoreId,
    string Detail,
    ExceptionSeverity Severity = ExceptionSeverity.Medium,
    string? DedupeKey = null,
    IReadOnlyDictionary<string, object>? Context = null);

/// <summary>
/// FAZA 6 / Y-34 — bir aşkarlama qaydası.
///
/// <para>
/// <b>Qayda SAF funksiyadır:</b> giriş faktları alır, tapıntı siyahısı qaytarır. DB-yə
/// toxunmur, istisna yazmır, bildiriş göndərmir — bunların hamısı motorun işidir. Belə
/// bölgü hər qaydanın ayrıca, sərhəd halları ilə test edilməsinə imkan verir.
/// </para>
/// </summary>
/// <typeparam name="TFacts">Qaydanın işlədiyi fakt dəsti.</typeparam>
public interface IExceptionRule<in TFacts>
{
    /// <summary>
    /// Qaydanın MƏNBƏ kodu (<c>exception_records.source</c>). Böyük hərflə, sabit —
    /// dedupe açarı və inbox filtri ona bağlıdır, dəyişdirmək köhnə sətirləri «yetim» edər.
    /// </summary>
    string Source { get; }

    /// <summary>İnsan oxuyan ad — icra hesabatında görünür.</summary>
    string TitleAz { get; }

    IReadOnlyList<ExceptionFinding> Evaluate(TFacts facts);
}

/// <summary>Bir qaydanın icra nəticəsi.</summary>
/// <param name="Source">Qaydanın mənbə kodu.</param>
/// <param name="Found">Qaydanın TAPDIĞI tapıntı sayı (kəsilmədən ƏVVƏL).</param>
/// <param name="Accepted">Hədddən sonra motora ötürülən say.</param>
/// <param name="Truncated">Hədd səbəbindən kəsilmə baş veribmi.</param>
/// <param name="FailureMessage">Qayda çökübsə səbəb; uğurlu icrada <c>null</c>.</param>
public sealed record RuleOutcome(
    string Source,
    int Found,
    int Accepted,
    bool Truncated,
    string? FailureMessage = null)
{
    public bool Failed => FailureMessage is not null;
}

/// <summary>
/// Bir icra dövrəsinin YEKUNU. Planlayıcı bunu loglayır və operator «gecə nə oldu»
/// sualına buradan cavab alır.
/// </summary>
public sealed record EngineRunReport(IReadOnlyList<RuleOutcome> Outcomes)
{
    public int RulesRun => Outcomes.Count;
    public int RulesFailed => Outcomes.Count(o => o.Failed);
    public int TotalAccepted => Outcomes.Sum(o => o.Accepted);
    public bool AnyTruncated => Outcomes.Any(o => o.Truncated);

    /// <summary>
    /// Bütün qaydalar çöküb — bu, «tapıntı yoxdur»dan TAMAMİLƏ fərqli haldır və
    /// planlayıcı onu xəta kimi göstərməlidir.
    /// </summary>
    public bool AllFailed => Outcomes.Count > 0 && Outcomes.All(o => o.Failed);
}

/// <summary>
/// FAZA 6 / Y-34 — aşkarlama qaydalarının REYESTRİ.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ExceptionEngineUseCase</c> yalnız «əl ilə istisna yaz» (Raise),
/// «baxıldı» və «rədd et» metodlarını daşıyırdı — yəni motor AŞKARLAMIRDI, sadəcə
/// başqasının tapdığını qeyd edirdi. Qayda reyestri (<c>register_rule</c>), icra hesabatı
/// və <c>EXCEPTION_MAX_FINDINGS_PER_RULE</c> həddi ümumiyyətlə yox idi; dörd
/// <c>EXCEPTION_*</c> Root parametri ölü qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə hədd VACİBDİR:</b> səhv yazılmış (və ya səhv konfiqurasiya edilmiş) bir qayda
/// minlərlə tapıntı verə bilər — məsələn tolerantlıq 0-a düşəndə HƏR işçi «gecikib» sayılır.
/// Hədssiz motor həmin gecə inbox-u doldurar, bildiriş kanalını boğar və REAL tapıntılar
/// itərdi. Hədd tapıntıları atmır — icranı KƏSİR və kəsilməni hesabatda GÖRÜNƏN edir.
/// </para>
///
/// <para>
/// <b>Bir qaydanın çökməsi digərlərini dayandırmır:</b> gecə dövrəsində bir qaydanın
/// istisnası bütün aşkarlamanı ləğv etsəydi, tək qüsurlu qayda sistemi kor edərdi.
/// Çökmə <see cref="RuleOutcome.FailureMessage"/>-də görünür.
/// </para>
/// </summary>
public sealed class ExceptionRuleRegistry<TFacts>
{
    private readonly List<IExceptionRule<TFacts>> _rules = new();

    /// <summary>Qeydiyyatdan keçmiş qaydalar (qeydiyyat sırası ilə).</summary>
    public IReadOnlyList<IExceptionRule<TFacts>> Rules => _rules;

    /// <summary>
    /// Qayda əlavə edir.
    /// <para>
    /// <b>Eyni <see cref="IExceptionRule{TFacts}.Source"/> İKİ DƏFƏ qeydiyyatdan keçə bilməz:</b>
    /// mənbə kodu dedupe açarının bir hissəsidir — iki qayda eyni kodla yazsaydı, biri
    /// digərinin tapıntısını «təkrar» sayıb sükutla udardı.
    /// </para>
    /// </summary>
    public ExceptionRuleRegistry<TFacts> Register(IExceptionRule<TFacts> rule)
    {
        if (rule is null) throw new ArgumentNullException(nameof(rule));
        if (string.IsNullOrWhiteSpace(rule.Source))
            throw new ArgumentException("Qaydanın mənbə kodu boş ola bilməz.", nameof(rule));

        if (_rules.Any(r => string.Equals(r.Source, rule.Source, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"«{rule.Source}» mənbə kodu ilə qayda ARTIQ qeydiyyatdadır. Mənbə kodu dedupe "
                + "açarının bir hissəsidir — təkrar kod bir qaydanın tapıntılarını digərinin "
                + "təkrarı kimi udardı.");

        _rules.Add(rule);
        return this;
    }

    /// <summary>
    /// Bütün qaydaları icra edir və tapıntıları TOPLAYIR (heç nə yazmır — yazma motorundur).
    /// </summary>
    /// <param name="facts">Bu dövrənin fakt dəsti.</param>
    /// <param name="maxFindingsPerRule">
    /// <c>EXCEPTION_MAX_FINDINGS_PER_RULE</c>. <b>0 və ya mənfi = hədd yoxdur.</b>
    /// </param>
    public (EngineRunReport Report, IReadOnlyList<(string Source, ExceptionFinding Finding)> Findings)
        Evaluate(TFacts facts, int maxFindingsPerRule)
    {
        var outcomes = new List<RuleOutcome>(_rules.Count);
        var collected = new List<(string, ExceptionFinding)>();

        foreach (var rule in _rules)
        {
            try
            {
                var found = rule.Evaluate(facts) ?? Array.Empty<ExceptionFinding>();
                var accepted = maxFindingsPerRule > 0 && found.Count > maxFindingsPerRule
                    ? found.Take(maxFindingsPerRule).ToArray()
                    : found;

                foreach (var finding in accepted) collected.Add((rule.Source, finding));

                outcomes.Add(new RuleOutcome(
                    rule.Source, found.Count, accepted.Count,
                    Truncated: accepted.Count < found.Count));
            }
            catch (Exception ex)
            {
                // Bir qaydanın çökməsi qalanlarını DAYANDIRMIR — bax sinif şərhi.
                outcomes.Add(new RuleOutcome(rule.Source, 0, 0, false, ex.Message));
            }
        }

        return (new EngineRunReport(outcomes), collected);
    }
}
