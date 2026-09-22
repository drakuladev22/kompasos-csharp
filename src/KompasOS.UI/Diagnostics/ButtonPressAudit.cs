using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// HƏR DÜYMƏYƏ BASIR VƏ BAZADA İZİNİ ÖLÇÜR.
///
/// <para>
/// <b>Sahibin sualı (2026-09-21):</b> «düymənin kod olaraq olmağı əsas deyil, əsas
/// basanda işləyirmi, sorğu göndərəndə görünürmü odur.» <see cref="InteractionAudit"/>
/// yalnız əmrin BAĞLI olduğunu görürdü — bu isə əmri İCRA EDİR və nəticəni bazadan
/// oxuyur.
/// </para>
///
/// <para>
/// <b>Ölçü aləti: <c>pg_stat_user_tables</c>.</b> Hər basışdan ƏVVƏL və SONRA bu
/// görünüşün anlıq şəkli götürülür. Fərq iki şeyi göstərir: hansı cədvəl OXUNDU
/// (<c>seq_scan + idx_scan</c>) və hansına YAZILDI (<c>n_tup_ins/upd/del</c>). Yəni
/// «sorğu getdimi» sualının cavabı təxmin deyil, ölçüdür.
/// </para>
///
/// <para>
/// <b>Niyə sətir saymır:</b> hansı düymənin hansı cədvələ toxunacağını əvvəlcədən
/// bilmək lazım gəlirdi — yəni alət yalnız GÖZLƏDİYİM şeyi tapardı. Statistika
/// görünüşü bunu tələb etmir: gözlənilməz cədvələ yazan düymə də görünür.
/// </para>
///
/// <para>
/// <b>TƏHLÜKƏLİ DÜYMƏLƏR BASILMIR</b> — bax <see cref="IsDangerous"/>. Qalanları
/// yalnız atılacaq QA şirkətində icra olunur.
/// </para>
/// </summary>
public sealed class ButtonPressAudit
{
    private readonly IServiceProvider _sp;
    private readonly Guid _tenantId;
    private readonly List<Press> _presses = new();

    /// <summary>
    /// Modal nəzarətçisi — basış zamanı AÇILAN dialoqu görmək üçün.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> «Məzuniyyət istə», «Köçürmə istə», «Təhvil qeydi yaz» kimi
    /// düymələr əvvəlcə GİRİŞ DİALOQU açır (tarix, filial, səbəb). Nəzarətçi onu bağlayır,
    /// əmr «istifadəçi ləğv etdi» yolu ilə sükutla qayıdır — nə status, nə baza izi.
    /// Hesabatda bu, «ölü düymə» kimi görünürdü, halbuki düymə işləyir; sadəcə audit
    /// forma doldura bilmir.
    /// </para>
    /// </summary>
    public ModalWatchdog? Watchdog { get; set; }

    /// <summary>
    /// SÜRƏTLİ İKİQAT KLİK rejimi — hər əmr ARDICIL İKİ dəfə işə salınır.
    ///
    /// <para>
    /// <b>Nə axtarılır:</b> ikinci basış birincinin işini TƏKRARLAYIRMI — yəni bazada
    /// dublikat sətir yaranırmı. Bu, istifadəçinin səbirsiz iki klikinin real nəticəsidir
    /// və adi auditdə GÖRÜNMÜR, çünki orada hər əmr bir dəfə basılır.
    /// </para>
    ///
    /// <para>
    /// <b>Nəticə «qüsur» yox, «baxılmalı» kimi yazılır:</b> bəzi əmr qanuni olaraq iki
    /// sətir yazır (məsələn əməliyyat + audit izi). Alət fərqi bilmir, ona görə qərar
    /// oxuyana buraxılır — yalançı «sındı» hesabatı doğrudan da sınmış sətri gizlədərdi.
    /// </para>
    /// </summary>
    public bool DoublePress { get; set; }

    public ButtonPressAudit(IServiceProvider sp, Guid tenantId)
    {
        _sp = sp;
        _tenantId = tenantId;
    }

    /// <param name="Route">Hansı ekranda.</param>
    /// <param name="Label">Düymənin üstündəki mətn.</param>
    /// <param name="Outcome">Nə oldu — hesabatın əsas sütunu.</param>
    /// <param name="Read">Oxunan cədvəllər.</param>
    /// <param name="Written">Yazılan cədvəllər.</param>
    private sealed record Press(
        string Route, string Label, string Outcome, string Read, string Written);

    public int Count => _presses.Count;

    /// <summary>
    /// BASILMAYAN düymələr. Siyahı QISADIR və hər sətrin səbəbi var: bunlar ya maşının
    /// öz konfiqurasiyasını dəyişir (DB keçidi, miqrasiya), ya geri qaytarıla bilməyən
    /// əməliyyatdır (silmə, deaktivasiya, kill-switch), ya da gəzintinin özünü dayandırır
    /// (çıxış, kiosk, pəncərə bağlama).
    /// </summary>
    /// <remarks>
    /// <b>TAM SÖZ üzrə üzləşdirilir, alt-sətir kimi YOX.</b> Əvvəl sadə
    /// <c>label.Contains(w)</c> idi və bu, auditin ən zərərli kor nöqtəsini yaratmışdı:
    /// «sil» hərfləri <b>«Fasiləyə çıx»</b> və <b>«Fasilədən qayıt»</b> sözlərinin içində
    /// keçir (Fa-<u>sil</u>-əyə), yəni proqramın ƏN ÇOX İŞLƏNƏN gündəlik əməliyyatı heç
    /// vaxt basılmırdı. Eyni səbəbdən «Bağlantını Test Et» «Bağla» sayılırdı.
    /// </remarks>
    private static readonly string[] DangerWords =
    {
        "sil", "çıxış", "kiosk", "bağla", "bağlayın", "baza", "dsn",
        "kill", "restore", "bərpa", "ləğv", "sıfırla",
    };

    /// <remarks>
    /// Bu köklərdə ÖN-UYĞUNLUQ doğrudur, çünki sonluq yalnız qrammatikadır:
    /// «Keçid» → «Keçidi», «Deaktiv» → «Deaktivləşdir». Yuxarıdakı tam-söz siyahısına
    /// qoysaydıq həmin variantlar yan keçərdi.
    /// </remarks>
    private static readonly string[] DangerStems =
    {
        "deaktiv", "blokla", "miqrasiya", "arxivləşdir", "quraşdır", "keçid",
    };

    /// <summary>Etiketi sözlərə bölən ayırıcılar — boşluq, durğu və sətir sonu.</summary>
    private static readonly char[] LabelSeparators =
        { ' ', '-', '/', ',', '.', '(', ')', '«', '»', '\n', '\r', '\t' };

    /// <summary>
    /// Etiket təhlükəli əməliyyatı bildirirmi.
    ///
    /// <para>
    /// Etiket SÖZLƏRƏ bölünür; söz ya tam üzləşir, ya da təhlükəli KÖKLƏ başlayır.
    /// «Fasiləyə» nə «sil»-ə bərabərdir, nə də onunla başlayır — yəni artıq kəsilmir.
    /// </para>
    /// </summary>
    private static bool IsDangerous(string label)
    {
        foreach (var raw in label.Split(LabelSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.ToLowerInvariant();
            if (DangerWords.Contains(word, StringComparer.Ordinal)) return true;
            if (DangerStems.Any(stem => word.StartsWith(stem, StringComparison.Ordinal))) return true;
        }
        return false;
    }

    /// <summary>
    /// Ekrandakı hər kliklənən düyməni basır. UI axınında çağırılmalıdır.
    /// </summary>
    public async Task PressAllAsync(DependencyObject root, string route, CancellationToken ct = default)
    {
        var selectedLists = SelectFirstRows(root);

        var buttons = Descendants(root)
            .OfType<ButtonBase>()
            .Where(b => b.IsVisible && b.IsEnabled)
            .Where(b => b is not DataGridColumnHeader && b.TemplatedParent is not Control)
            .Where(b => b.Command is not null)
            .ToList();

        foreach (var button in buttons)
        {
            var label = Describe(button);
            if (IsDangerous(label))
            {
                _presses.Add(new Press(route, label, "BASILMADI — təhlükəli siyahıda", "-", "-"));
                continue;
            }

            var command = button.Command!;
            var parameter = button.CommandParameter;

            if (!command.CanExecute(parameter))
            {
                _presses.Add(new Press(route, label, "sönük — CanExecute false", "-", "-"));
                continue;
            }

            // SEÇİMİ HƏR BASIŞDAN ƏVVƏL TƏKRARLA. Ekran açılanda siyahılar HƏLƏ BOŞDUR —
            // data asinxron gəlir. Yalnız başlanğıcda seçsəydik (ilk variant belə idi),
            // «Yenilə» siyahını dolduranadək seçiləcək sətir olmazdı və növbəti düymə
            // yenə «Əvvəlcə işçi seçin» qapısına dəyərdi. Ölçüldü: `face-enrollment`
            // ekranında məhz bu baş verdi.
            selectedLists += SelectFirstRows(root);

            var before = await SnapshotAsync(ct).ConfigureAwait(true);
            var statusBefore = ReadStatuses(button.DataContext);
            var dialogsBefore = Watchdog?.ClosedCount ?? 0;
            KompasDialog.LastAuditedMessage = null;
            string outcome;

            try
            {
                command.Execute(parameter);

                // İKİNCİ BASIŞ — birincini GÖZLƏMƏDƏN. Səbirsiz istifadəçi məhz belə
                // edir; `await`-dən sonra basmaq təkrar-giriş qapısını sınamazdı.
                if (DoublePress && command.CanExecute(parameter)) command.Execute(parameter);

                // Async əmr DƏRHAL qayıdır — gözləməsək bazaya baxmaq vaxtından əvvəl
                // olar və HƏR yazan düymə «heç nə etmədi» görünərdi.
                // 6 saniyə: ÖLÇÜLDÜ — 15 saniyə ilə bir rol ~70 dəqiqə çəkirdi və yeddi
                // rol bir günə sığmırdı. Real sorğu bu bazada 1 saniyədən azdır; həddi
                // aşan çağırış onsuz da «cavab vermədi» kimi yazılır.
                if (command is IAsyncRelayCommand async && async.ExecutionTask is { } task)
                    await task.WaitAsync(TimeSpan.FromSeconds(6), ct).ConfigureAwait(true);

                outcome = KompasDialog.LastAuditedMessage is { } dialog
                    ? "dialoq: " + Short(dialog)
                    : "icra olundu";
            }
            catch (TimeoutException)
            {
                // AUDİTİN ÖZ HƏDDİ, ÇÖKMƏ DEYİL. Əvvəl bu hal «TimeoutException» kimi
                // yazılırdı və hesabatı oxuyan onu qəza sanırdı — halbuki həmin sətirlərdə
                // «oxudu/YAZDI» izi var, yəni düymə işini GÖRÜB, sadəcə 6 saniyəyə
                // sığmayıb. Ayrı etiket bu iki halı qarışdırmır.
                outcome = "6 saniyəyə bitmədi (audit gözləməni kəsdi — düymə işini davam etdirir)";
            }
            catch (Exception ex)
            {
                outcome = ex.GetType().Name + ": " + Short(ex.GetBaseException().Message);
            }

            var after = await SnapshotAsync(ct).ConfigureAwait(true);

            // EKRANIN CAVABI. Bu olmadan «sorğu getmədi» sətrində ölü düymə ilə HAQLI
            // rədd («filial təyin edilməyib») fərqlənmirdi — auditin ən böyük kor nöqtəsi
            // məhz bu idi.
            var said = Changed(statusBefore, ReadStatuses(button.DataContext));
            if (said is not null) outcome += " | ekran: " + Short(said);

            // Basış GİRİŞ DİALOQU açdısa nəticə şərtlidir — audit formanı doldura bilmir.
            if ((Watchdog?.ClosedCount ?? 0) > dialogsBefore)
                outcome += " | GİRİŞ DİALOQU açdı — audit ləğv etdi (forma doldurulmur)";

            var written = Diff(before, after, reads: false);
            if (DoublePress && HasMultiInsert(before, after))
                outcome += " | İKİQAT? eyni cədvələ 2+ yazı — baxılmalı";

            _presses.Add(new Press(route, label, outcome,
                Diff(before, after, reads: true), written));
        }

        if (selectedLists > 0)
            _presses.Add(new Press(route, $"(audit {selectedLists} siyahıda birinci sətri seçdi)",
                "hazırlıq — düymə basılmadı", "-", "-"));
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Baza statistikası
    // ─────────────────────────────────────────────────────────────────────────

    private sealed record TableStat(long Reads, long Writes);

    private const string StatSql = @"
        SELECT relname,
               COALESCE(seq_scan, 0) + COALESCE(idx_scan, 0)                        AS reads,
               COALESCE(n_tup_ins, 0) + COALESCE(n_tup_upd, 0) + COALESCE(n_tup_del, 0) AS writes
          FROM pg_stat_user_tables
         WHERE schemaname = 'kompasos'";

    /// <summary>
    /// Statistika bağlantısı BİR DƏFƏ açılır və audit boyu saxlanılır.
    ///
    /// <para>
    /// Hər anlıq şəkil üçün yeni bağlantı açmaq yüzlərlə əlavə gediş-gəliş demək idi
    /// (hər basışda İKİ şəkil). Uzaq pooler-də bu, auditin özünü ölçdüyündən yavaş
    /// edirdi.
    /// </para>
    /// </summary>
    private NpgsqlConnection? _statConnection;

    /// <summary>
    /// HƏR SİYAHIDA BİRİNCİ SƏTİR SEÇİLİR — basışdan ƏVVƏL.
    ///
    /// <para>
    /// <b>Niyə əlavə olundu.</b> Audit indiyədək BOŞ seçimlə basırdı və ekranlar haqlı
    /// olaraq «Əvvəlcə sorğu seçin», «Heç bir işçi seçilməyib», «Təsdiq üçün cihaz seçin»
    /// qaytarırdı. Yəni həmin düymələrin ƏSL kodu heç vaxt icra olunmurdu: hesabatda
    /// «işlədi» yazılırdı, halbuki yalnız validasiya qapısı işləmişdi.
    /// </para>
    ///
    /// <para>
    /// <b>Bu, nəzəri boşluq deyil.</b> Sahibin bildirdiyi «üz qeydiyyatı — kadr alınmadı»
    /// qüsuru MƏHZ burada gizlənmişdi: səhv yalnız işçi SEÇİLƏNDƏN sonra üzə çıxırdı
    /// (2026-09-22). Seçim olmadan audit onu heç vaxt tapa bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə yalnız BİRİNCİ sətir:</b> hər sətri gəzmək qaçış müddətini sətir sayına
    /// vurardı. Bir sətir «boş seçim» qapısını keçmək üçün kifayətdir — məqsəd datanı
    /// yoxlamaq deyil, KOD YOLUNU açmaqdır.
    /// </para>
    ///
    /// <para>
    /// <b>Yazma riski yoxdur:</b> seçim UI vəziyyətidir, sorğu göndərmir. Təhlükəli
    /// düymələr onsuz da basılmır (<see cref="IsDangerous"/>), yəni seçilmiş sətir
    /// «Sil» ilə birləşə bilməz.
    /// </para>
    /// </summary>
    private static int SelectFirstRows(DependencyObject root)
    {
        var selected = 0;

        foreach (var selector in Descendants(root).OfType<Selector>())
        {
            if (!selector.IsVisible || !selector.IsEnabled) continue;
            if (selector.SelectedIndex >= 0) continue;          // istifadəçi/ekran onsuz da seçib
            if (selector.Items.Count == 0) continue;            // boş siyahı — seçiləcək sətir yoxdur

            try
            {
                selector.SelectedIndex = 0;
                selected++;
            }
            catch (Exception)
            {
                // Bəzi siyahılar seçimi bloklayır (yalnız-oxu şablon). Audit dayanmır.
            }
        }

        return selected;
    }

    /// <summary>
    /// Hər hansı cədvələ İKİ və daha çox yazı gedibmi — dublikat şübhəsinin imzası.
    ///
    /// <para>
    /// <b>Niyə «şübhə», «qüsur» deyil:</b> bir əmr qanuni olaraq iki sətir yaza bilər
    /// (əməliyyat + audit izi ayrı cədvəllərdədir, lakin bəzi axın eyni cədvələ iki sətir
    /// yazır). Alət fərqi bilmir; «sındı» yazsaydı hesabat yalançı siqnalla dolar və
    /// HƏQİQİ dublikat onların arasında itərdi.
    /// </para>
    /// </summary>
    private static bool HasMultiInsert(
        Dictionary<string, TableStat> before, Dictionary<string, TableStat> after)
    {
        foreach (var (table, now) in after)
        {
            var was = before.TryGetValue(table, out var b) ? b.Writes : 0;
            if (now.Writes - was >= 2) return true;
        }
        return false;
    }

    private async Task<Dictionary<string, TableStat>> SnapshotAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, TableStat>(StringComparer.Ordinal);
        var config = _sp.GetService<IConfigManager>();
        if (config is null) return result;

        try
        {
            if (_statConnection is null)
            {
                var source = await KompasOS.Infrastructure.Database.NpgsqlDataSourceProvider
                    .For(config).GetAsync(ct).ConfigureAwait(false);
                if (source is null) return result;
                _statConnection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
            }

            var connection = _statConnection;
            await using var command = new NpgsqlCommand(StatSql, connection);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);

            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                result[reader.GetString(0)] = new TableStat(reader.GetInt64(1), reader.GetInt64(2));
        }
        catch (Exception)
        {
            // Statistika oxunmasa audit dayanmır — sadəcə həmin sətirdə «-» görünür.
        }

        return result;
    }

    private static string Diff(
        Dictionary<string, TableStat> before, Dictionary<string, TableStat> after, bool reads)
    {
        var changed = new List<string>();

        foreach (var (table, now) in after)
        {
            var was = before.TryGetValue(table, out var b) ? b : new TableStat(0, 0);
            var delta = reads ? now.Reads - was.Reads : now.Writes - was.Writes;
            if (delta > 0) changed.Add($"{table}({delta})");
        }

        if (changed.Count == 0) return "-";
        changed.Sort(StringComparer.Ordinal);
        return changed.Count <= 6
            ? string.Join(", ", changed)
            : string.Join(", ", changed.Take(6)) + $" +{changed.Count - 6}";
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Hesabat
    // ─────────────────────────────────────────────────────────────────────────

    public string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("DÜYMƏ BASMA AUDİTİ — hər düymə basıldı, bazadakı izi ölçüldü");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine();
        sb.AppendLine("Ölçü: `pg_stat_user_tables` anlıq şəkli basışdan ƏVVƏL və SONRA.");
        sb.AppendLine("«OXUDU» = seq_scan+idx_scan artdı, «YAZDI» = n_tup_ins/upd/del artdı.");
        sb.AppendLine("Statistika bütün sessiyalar üzrədir — fon işçisi az miqdarda səs-küy");
        sb.AppendLine("yarada bilər, ona görə yalnız ARTIM göstərilir, mütləq rəqəm yox.");
        sb.AppendLine();

        var pressed = _presses.Where(p => p.Outcome is not "BASILMADI — təhlükəli siyahıda").ToList();
        var wrote = pressed.Count(p => p.Written != "-");
        var read = pressed.Count(p => p.Read != "-" && p.Written == "-");
        var silent = pressed.Count(p => p.Read == "-" && p.Written == "-");

        sb.AppendLine(CultureInfo.InvariantCulture, $"Basıldı      : {pressed.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  BAZAYA YAZDI : {wrote}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  yalnız oxudu : {read}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  BAZAYA HEÇ NƏ: {silent}  ← diqqət tələb edir");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Basılmadı    : {_presses.Count - pressed.Count} (təhlükəli)");
        sb.AppendLine();

        // «NƏ ÇÖKDÜ» SUALINA BİRBAŞA CAVAB. Əvvəl bu rəqəm yox idi və oxuyan onu
        // sətirləri sayaraq çıxarmalı olurdu — halbuki hesabatın əsas sualı budur.
        // Auditin öz 6 saniyəlik həddi BURAYA DAXİL DEYİL: o, çökmə deyil (həmin
        // sətirlərdə baza izi var, yəni düymə işini görüb).
        var crashed = pressed.Where(p => p.Outcome.Contains("Exception", StringComparison.Ordinal)).ToList();
        var slow = pressed.Count(p => p.Outcome.StartsWith("6 saniyəyə", StringComparison.Ordinal));

        sb.AppendLine(CultureInfo.InvariantCulture, $"İSTİSNA ATDI : {crashed.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"6 san.-ə sığmadı: {slow} (audit gözləməni kəsdi — çökmə deyil)");
        sb.AppendLine();

        if (crashed.Count > 0)
        {
            sb.AppendLine("İSTİSNA ATAN DÜYMƏLƏR");
            sb.AppendLine(new string('-', 78));
            foreach (var p in crashed)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{p.Route}] «{p.Label}» → {p.Outcome}");
            sb.AppendLine();
        }

        // ƏN VACİB SİYAHI ƏVVƏLDƏ: basıldı, amma bazaya heç bir sorğu getmədi.
        var suspicious = pressed.Where(p => p.Read == "-" && p.Written == "-").ToList();
        if (suspicious.Count > 0)
        {
            sb.AppendLine("BASILDI, LAKİN BAZAYA HEÇ BİR SORĞU GETMƏDİ");
            sb.AppendLine(new string('-', 78));
            sb.AppendLine("(Bir qismi normaldır — yerli ekran açan/bağlayan düymələr.)");
            sb.AppendLine();
            foreach (var p in suspicious)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{p.Route}] «{p.Label}» → {p.Outcome}");
            sb.AppendLine();
        }

        sb.AppendLine("TAM SİYAHI — ekran üzrə");
        sb.AppendLine(new string('-', 78));

        foreach (var byRoute in _presses.GroupBy(p => p.Route))
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"### {byRoute.Key}");
            foreach (var p in byRoute)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  «{p.Label}» → {p.Outcome}");
                if (p.Written != "-") sb.AppendLine(CultureInfo.InvariantCulture, $"      YAZDI : {p.Written}");
                if (p.Read != "-") sb.AppendLine(CultureInfo.InvariantCulture, $"      oxudu : {p.Read}");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// DataContext-in «status/mesaj» xassələrinin anlıq şəkli.
    ///
    /// <para>
    /// <b>Niyə refleksiya:</b> hər ekranın öz modeli var və sahənin adı da fərqlidir
    /// (<c>StatusMessage</c>, <c>ActionStatus</c>, <c>PointsStatus</c>…). Ortaq interfeys
    /// yoxdur, ona görə ad üzrə axtarılır. Bu, YALNIZ diaqnostika kodudur — məhsul
    /// heç yerdə belə etmir.
    /// </para>
    ///
    /// <para>
    /// Alt-obyektlərə BİR səviyyə enilir: «Şəxsi kabinet» statusu <c>Home.ActionStatus</c>
    /// kimi iç modeldədir və yalnız üst səviyyəyə baxsaydıq görünməzdi.
    /// </para>
    /// </summary>
    private static Dictionary<string, string> ReadStatuses(object? context)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (context is null) return result;

        Collect(context, string.Empty, depth: 0);
        return result;

        void Collect(object target, string prefix, int depth)
        {
            foreach (var property in target.GetType().GetProperties(
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0) continue;

                var name = property.Name;
                var isStatus = name.Contains("Status", StringComparison.Ordinal)
                            || name.Contains("Message", StringComparison.Ordinal)
                            || name.Contains("Notice", StringComparison.Ordinal)
                            || name.Contains("Error", StringComparison.Ordinal);

                object? value;
                try { value = property.GetValue(target); }
                catch (Exception) { continue; }   // xassə istisna atsa audit dayanmır

                if (isStatus && property.PropertyType == typeof(string))
                {
                    result[prefix + name] = value as string ?? string.Empty;
                    continue;
                }

                // Bir səviyyə dərinlik: yalnız ÖZ ekran modellərimiz (kitabxana tipləri yox).
                if (depth == 0 && value is not null && !property.PropertyType.IsValueType
                    && property.PropertyType.Namespace?.StartsWith("KompasOS", StringComparison.Ordinal) == true)
                {
                    Collect(value, name + ".", depth + 1);
                }
            }
        }
    }

    /// <summary>Basışdan sonra DƏYİŞƏN status mətni — dəyişməyən köhnə mesajdır, səs-küydür.</summary>
    private static string? Changed(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        foreach (var (key, now) in after)
        {
            if (string.IsNullOrWhiteSpace(now)) continue;
            if (before.TryGetValue(key, out var was) && string.Equals(was, now, StringComparison.Ordinal)) continue;
            return now;
        }
        return null;
    }

    private static string Describe(FrameworkElement element)
    {
        if (element is ContentControl { Content: string text } && !string.IsNullOrWhiteSpace(text))
            return text.Trim();

        var inner = Descendants(element).OfType<TextBlock>()
            .Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (inner is not null) return inner.Trim();

        if (element.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip)) return tip.Trim();

        var automation = System.Windows.Automation.AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(automation)) return automation.Trim();

        return string.IsNullOrWhiteSpace(element.Name) ? "(adsız)" : element.Name;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static string Short(string text)
    {
        var line = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length > 110 ? line[..110] + "…" : line;
    }
}
