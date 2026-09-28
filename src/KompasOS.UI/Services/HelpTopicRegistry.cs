using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.UI.Services;

/// <summary>
/// SPEC bölmə 7 — Yardım Mərkəzi (Help Center).
/// <para>
/// Hər əsas ekranın başlığında sağda <c>?</c> düyməsi göstərilir. Kliklədikdə açılan
/// popup ekran haqqında qısa açıqlama verir: nə edir, kim istifadə edir, təhlükəsizlik
/// qeydi. Məzmun static in-memory registry-dədir — icazə matrisindən asılı deyil,
/// hər rolun görə biləcəyi ekran üçün eyni izahat gəlir. Şəbəkə çağırışı yoxdur —
/// method async yalnız gələcəkdə uzaq mənbə (CMS) əlavə edilsin deyə saxlanılıb.
/// </para>
/// </summary>
public interface IHelpTopicRegistry
{
    Task<HelpTopic?> GetTopicAsync(string routeKey, CancellationToken ct = default);
    IReadOnlyList<string> AvailableRoutes { get; }
}

/// <summary>
/// Yardım mövzusu — başlıq + Azərbaycan dilində qısa mətn (≈50-100 söz).
/// <para>
/// <b>Body-də markdown-lite:</b> <c>**qalın**</c> paraqrafı vurğulamaq üçün. Popup XAML
/// bu işarələri <c>Run</c>/<c>Bold</c> inline-larına çevirir. Boş sətir = paraqraf ayrıcı.
/// </para>
/// </summary>
public sealed record HelpTopic(string Route, string Title, string Body);

/// <summary>
/// SPEC bölmə 7 — hardcoded məzmun kataloqu. Yeni ekran əlavə edildikdə burada bir sətir
/// artır — CMS xarici asılılıq yaratmasın deyə static saxlanılır.
/// </summary>
public sealed class HelpTopicRegistry : IHelpTopicRegistry
{
    private static readonly IReadOnlyDictionary<string, HelpTopic> _topics = Build();

    public IReadOnlyList<string> AvailableRoutes { get; } = new List<string>(_topics.Keys).AsReadOnly();

    public Task<HelpTopic?> GetTopicAsync(string routeKey, CancellationToken ct = default)
    {
        _topics.TryGetValue(routeKey ?? string.Empty, out var topic);
        return Task.FromResult(topic);
    }

    private static IReadOnlyDictionary<string, HelpTopic> Build()
    {
        var t = new Dictionary<string, HelpTopic>();

        void Add(string route, string title, string body) => t[route] = new HelpTopic(route, title, body);

        Add("login", "Giriş ekranı",
            "**Kim üçün:** Bütün istifadəçilər.\n\n" +
            "Bu ekran işçi ID və PIN vasitəsilə sistemə daxil olmaq üçündür. 5 uğursuz cəhddən " +
            "sonra hesab müvəqqəti bloklanır (system_limits parametri). Root/HR üçün əlavə TOTP " +
            "(2FA) tələb oluna bilər.\n\n" +
            "**Təhlükəsizlik:** PIN Argon2id ilə hash-lanır; server saatı «Etibarsız» statusdadırsa " +
            "giriş rədd edilir.");

        Add("admin", "Admin idarəetmə paneli",
            "**Kim üçün:** HR Admin, Mağaza Meneceri, CEO, Root.\n\n" +
            "Sistemin ümumi vəziyyətini göstərir: DB sağlamlığı, aktiv istifadəçi sayı, gün " +
            "ərzində baş verən əsas hadisələr. Sürətli əməliyyatlar (backup, cache təmizlə) " +
            "buradan işə salınır.");

        Add("employees", "İşçilər kataloqu",
            "**Kim üçün:** HR Admin, Mağaza Meneceri, CEO, Root.\n\n" +
            "İşçi qeydiyyatının tam siyahısı — ad, mövqe, rol, status. Filter və axtarış ilə " +
            "işə salına bilər. Yeni işçi yaratmaq, mövqeyi dəyişmək və ya dayandırmaq (deaktiv) " +
            "əməliyyatları burada aparılır.\n\n" +
            "**Təhlükəsizlik:** Rol dəyişikliyi RoleGuard tərəfindən yoxlanılır — sərt " +
            "iyerarxiya: bərabər və ya yuxarı roldakı istifadəçini redaktə etmək olmaz.");

        Add("leave-verification", "Qayıdış təsdiqi",
            "İşçi «Qayıtdım» deyəndən sonra qayıdışı təsdiqləyirsiniz. Gecikmə cəriməsi " +
            "TƏSDİQLƏNMİŞ faktiki qayıdış vaxtına görə hesablanır — düymənin basıldığı ana " +
            "görə YOX. Vaxt səhvdirsə «Vaxtı düzəlt» ilə səbəb yazaraq dəyişin; 30 dəqiqədən " +
            "böyük düzəliş ikinci təsdiqləyici (cüt nəzarət) tələb edir. Dərəcə Root Control-da " +
            "0-dırsa gecikmə qeydə alınır, lakin pul cəriməsi yaranmır.");

        Add("daily-attendance", "Gündəlik tabel",
            "**Kim üçün:** Mağaza Meneceri, HR Admin, CEO, Root.\n\n" +
            "Bir mağazanın bir gününə aid davamiyyət vərəqəsi. Statuslar (gəlib / gecikib / " +
            "gəlməyib / məzuniyyətdə) səhər check-in və icazə qeydlərindən AVTOMATİK çıxarılır — " +
            "əl ilə dəyişdirilə BİLMƏZ. Menecerin işi uyğunsuzluğu izah etmək və tabeli " +
            "imzalamaqdır.\n\n" +
            "**Uyğunsuzluq nədir:** plan «iş günü», fakt qeyd yoxdur → GƏLMƏYİB; plan " +
            "«istirahət», amma işçi işdə görünüb → PLANSIZ İŞDƏ. Belə sətirlər qırmızı " +
            "işarələnir; imzalamazdan əvvəl onlara qeyd yazın.\n\n" +
            "**Təsdiq:** imza tarixi SERVER saatından götürülür, klik anından yox. İmzalanmış " +
            "tabel yalnız İKİ ŞƏXS təsdiqi ilə geri açıla bilər — ikinci şəxs öz PIN kodunu " +
            "daxil etməli və ən az 10 simvolluq səbəb yazılmalıdır. Hər geri açılış dəyişməz " +
            "audit jurnalına düşür.");

        Add("stores", "Filial (mağaza) reyestri",
            "**Kim üçün:** Root, CEO («Rol/vəzifə yarat» hardlock: ROOT_CEO).\n\n" +
            "Şirkətin filial siyahısı. Yeni filial açmaq, adı/brendi/ünvanı düzəltmək və " +
            "bağlanan filialı sıradan çıxarmaq burada aparılır.\n\n" +
            "**Kod dəyişmir:** filial kodu toplu idxal fayllarının işlətdiyi xarici açardır — " +
            "yaradıldıqdan sonra redaktə oluna bilməz. Səhv kodla açılmış filial deaktiv " +
            "edilib yenisi yaradılır.\n\n" +
            "**Silmə YOXDUR:** davamiyyət, cərimə və tabel tarixçəsi filiala bağlıdır. " +
            "Bağlanan filial yalnız DEAKTİV olunur — sətir bazada qalır, tarixçə sahibsiz " +
            "qalmır.\n\n" +
            "**Saat qurşağı real təsirlidir:** gündəlik tabelin «gün bitdimi» qərarı məhz " +
            "filialın qurşağına görə verilir. Dəyər bazanın tanıdığı adlar siyahısından " +
            "seçilir (məsələn «Asia/Baku») — sərbəst mətn qəbul edilmir.");

        Add("fines-review", "Cərimə baxış növbəsi",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "İşçilər tərəfindən etirazı olan cərimələr burada baxılır. Hər cərimə üçün " +
            "orijinal səbəb, işçinin etirazı və qərar qeydə alınır. Rədd üçün ən az 10 " +
            "simvollu izahat tələb olunur (AttendanceApprovalUseCase.MinRejectReasonLength).");

        Add("users", "İstifadəçi İdarəetməsi",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "İstifadəçi hesabları: PIN sıfırlama, 2FA sıfırlama, hesab bloklama/açma. Rol " +
            "dəyişiklikləri bütün hallarda audit log-a yazılır və istifadəçi növbəti girişində " +
            "yeni rolu görür.");

        Add("positions", "Vəzifə idarəetməsi",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Mövqelər və onların standart icazə flag-lərini idarə edir. Yeni mövqe " +
            "yaradıldıqda default sistem rolu (Employee/StoreManager/...) təyin edilməlidir. " +
            "İcazə flag-lərinin hardlock səviyyəsi (ROOT_ONLY, ROOT_CEO, s.) tənzimlənə " +
            "bilməz — struktur zəmanətdir.\n\n" +
            "**Sistem rolları** (Satıcı, Mağaza Meneceri, Kamera, HR, Admin) rolun tərifidir və " +
            "dəyişdirilmir — İSTİSNA: iki söhbət kanalı («Texniki dəstəklə əlaqə», «Filiallar arası " +
            "söhbət») və KPI/hədiyyə səlahiyyətləri («Aylıq satış xallarını təsdiqlə», «Hədiyyə " +
            "kataloqunu idarə et», «Hədiyyə sorğularını icra et») hər rol üçün ayrıca açılıb-bağlana " +
            "bilər. Öz xalını təsdiqləmək və öz hədiyyəsini göndərmək isə heç kimə açılmır. Dəyişiklik həmin roldakı " +
            "işçilərə növbəti girişdə tətbiq olunur və audit jurnalına rol + icazə adı ilə yazılır. " +
            "Başqa icazə lazımdırsa yeni rol yaradın və ya işçiyə fərdi icazə verin.");

        Add("sales-points-monthly", "Aylıq Satış Xalları",
            "**Kim üçün:** «Aylıq satış xallarını təsdiqlə» səlahiyyəti olanlar (defolt: CEO; Root " +
            "vəzifə matrisində istənilən rola verə bilər).\n\n" +
            "1C-dən gələn satışlar işçi üzrə aylıq cəmlənir və xala çevrilir: cəm Root parametrindəki " +
            "dərəcəyə bölünür və aşağı yuvarlaqlaşdırılır (1000 AZN = 1 xal olarsa 4 750 AZN = 4 xal). " +
            "Xal avtomatik yazılmır — işçiləri seçib «Seçilənləri təsdiqlə» basanda yazılır.\n\n" +
            "Eyni ayı təkrar təsdiqləmək təhlükəsizdir: yalnız fərq (sonradan gələn satışın xalı) yazılır. " +
            "«Şübhəli satışlar» növbəsindəki sənədlər işçiyə bağlanana qədər xal vermir. Öz xalınızı " +
            "təsdiqləyə bilməzsiniz. Xallar aydan-aya köçür — işçi hədiyyə götürməsə yığılır.");

        Add("reward-catalog", "Hədiyyə Kataloqu",
            "**Kim üçün:** «Hədiyyə kataloqunu idarə et» səlahiyyəti olanlar (defolt: CEO; Root " +
            "istənilən rola verə bilər).\n\n" +
            "İşçilərin satış xalını dəyişə biləcəyi hədiyyələr: ad, xal qiyməti və istəyə görə stok " +
            "(boş = hədsiz). Hədiyyə silinmir, passivləşdirilir — gözləyən sorğular yenə qərar alır. " +
            "Qiymət dəyişsə artıq verilmiş sorğular köhnə qiymətlə qalır.");

        Add("reward-requests", "Hədiyyə Sorğuları",
            "**Kim üçün:** «Hədiyyə sorğularını icra et» səlahiyyəti olanlar (defolt: CEO; Root " +
            "başqasına verə bilər). Yeni sorğu gələndə bu şəxslərə bildiriş düşür.\n\n" +
            "İşçi hədiyyəni istəyəndə xalı bloklanır və sorğu «Gözləyir» olur. «Təsdiqlə» — işçi " +
            "«hazırlanır» görür; «Göndərildi» — işçiyə bildiriş gedir; «Rədd et» — səbəb məcburidir, " +
            "xal işçiyə qayıdır, stok bərpa olunur. Öz sorğunuz barədə qərar verə bilməzsiniz.");

        Add("announcements", "Elanlar",
            "**Kim üçün:** «Elan yayımla» səlahiyyəti olanlar (defolt: Root, CEO, HR Admin; " +
            "Root ayrıca şəxsə də verə bilər).\n\n" +
            "Bütün filiallara və ya seçilmiş filiallara bir-tərəfli bildiriş göndərir — cavab " +
            "verilmir. Bayram kimi hər il dəyişən günlər üçün başlanğıc/bitmə tarixi seçilə " +
            "bilər: elan yalnız həmin aralıqda işçi ekranında görünür. Tarix boş buraxılsa " +
            "elan tarixsizdir və geri çəkilənə qədər görünür.\n\n" +
            "**Təhlükəsizlik:** elan SİLİNMİR — «Geri çək» yalnız yeni görüntülənməni dayandırır, " +
            "sətir audit izi kimi qalır. Tarix sahələri bağlıdırsa bazada 002 miqrasiyası icra " +
            "edilməyib; səbəb ekranın yuxarısında yazılır.");

        Add("profile", "İşçi profili",
            "**Kim üçün:** Bütün işçilər öz profillərini görür.\n\n" +
            "Şəxsi məlumat, iş qrafiki, tənəffüs limitləri, ümumi işlədiyi saatlar. Fotoşəkil " +
            "dəyişikliyi yalnız Face Control enrollment prosesindən keçir — sərbəst upload " +
            "yoxdur ki, saxta şəkil enrollment-i pozmasın.");

        Add("documents", "İşçi Sənədləri",
            "**Kim üçün:** HR Admin, işçi (yalnız öz sənədlərini).\n\n" +
            "İş müqaviləsi, əmək kitabçası, tibbi arayış və s. sənədlərin yüklənməsi və " +
            "izlənməsi. Vaxtı keçmiş sənədlər avtomatik qırmızı işarələnir (Document Compliance " +
            "ekranında ümumiləşdirilir).");

        Add("backup", "Ehtiyat nüsxə",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Şirkətin BÜTÜN məlumatı (yalnız bu şirkətin) hər gecə şifrəli fayla yazılır. Fayl " +
            "yazıldıqdan sonra oxunub hər cədvəl yoxlanılır — siyahıda yalnız yoxlanmış nüsxələr görünür.\n\n" +
            "**Quraşdırma:** qovluq (ofis serverində şəbəkə qovluğu və ya xarici disk) və bərpa şifrəsi. " +
            "Nüsxəni hər gün həmin qovluğa çıxışı olan ilk açıq kompüter alır; gecə sönülü kompüterlər " +
            "səhər açılanda buraxılmış nüsxəni götürür.\n\n" +
            "**Bərpa şifrəsi:** fayl yalnız onunla açılır. Şifrə itsə nüsxələri heç kim aça bilməz — " +
            "kağıza yazıb seyfdə saxlayın. «Yoxla» nüsxəni şifrə ilə açıb tam olduğunu təsdiqləyir.\n\n" +
            "**Bərpa:** giriş ekranında Ctrl+Shift+K → «Nüsxədən bərpa». Lazım olan: .kbak faylı, bərpa " +
            "şifrəsi və BOŞ bazanın bağlantı sətri — nüsxə mövcud bazanın üstünə yazılmır. Bərpa login " +
            "tələb etmir (əsas baza sıradan çıxanda heç kim girə bilmir). Parol/PIN pepper-i nüsxədədir, " +
            "yəni bərpadan sonra hamı öz parolu ilə girir. Uğurdan sonra «Bu bazaya keç» proqramı ora " +
            "yönəldir (yalnız sistem köhnə bazaya qoşula bilmədikdə).\n\n" +
            "**Xəbərdarlıq:** nüsxə alınmasa və ya 26 saatdan çox köhnələrsə, zəngə bildiriş gəlir.");

        Add("erp", "1C ERP bağlantısı",
            "**Kim üçün:** CEO, Root.\n\n" +
            "1C serverlərinin qeydiyyatı: HTTP, COM və File Exchange rejimləri dəstəklənir. " +
            "«Test Connection» hər qeyddən sonra əlçatanlığı yoxlayır; uğursuzluqda " +
            "avtomatik rollback aparılır və köhnə bağlantı bərpa olunur.");

        Add("telegram", "Telegram bot konfiqurasiyası",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Dəstək bot-u üçün token və çat ID-lərinin idarəsi. Token AES-256-GCM ilə " +
            "şifrələnib saxlanılır — ekranda göstərilmir, yalnız yenilənə bilər.");

        Add("webhooks", "Webhook qeydiyyatı",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Xarici sistemlərə hadisə push-u üçün URL-lərin qeydiyyatı. Hər webhook HMAC-SHA256 " +
            "imza ilə göndərilir — qəbul edən tərəf paylaşılan açarla təsdiqləyə bilər. " +
            "Uğursuz göndərmələr geri təkrar cəhd növbəsinə qoyulur.");

        Add("plugins", "Modul İdarəetməsi",
            "**Kim üçün:** Root (ROOT_ONLY hardlock).\n\n" +
            "Quraşdırılmış plugin-lərin siyahısı, təsdiq/deaktiv/silmə əməliyyatları. Yeni " +
            "plugin PENDING_APPROVAL statusunda doğulur — ayrıca kliklə aktivləşdirilməlidir.\n\n" +
            "**Təhlükəsizlik:** Plugin ROOT icazələri ilə işləyir; yalnız imzası doğrulanan " +
            "paketlər sistemdə qeyd olunur.");

        Add("db-switch", "Verilənlər bazası keçidi",
            "**Kim üçün:** Root.\n\n" +
            "Aktiv DB endpoint-inin dəyişdirilməsi (Postgres/Supabase). Yalnız maintenance-" +
            "window daxilində icazəlidir. Keçid zamanı offline buffer drain-lənir və miqrasiya " +
            "eventləri qeyd olunur.\n\n" +
            "**Təhlükəsizlik:** Yanlış keçid bütün istifadəçiləri kəsə bilər — hər dəfə " +
            "dual-control təsdiqi tələb olunur.");

        Add("catalog", "Məhsul kataloqu",
            "**Kim üçün:** HR Admin, Mağaza Meneceri, CEO, Root.\n\n" +
            "1C-dən sinxronlaşan məhsul kataloqu. Manual redaktə də mümkündür, lakin növbəti " +
            "sinxronlaşdırmada 1C üstün gəlir. Xal (points) hesablanmasında bu kataloqdan " +
            "istifadə edilir.");

        Add("sales-review", "Satış təsdiq növbəsi",
            "**Kim üçün:** Kamera Nəzarətçisi (yalnız), HR Admin (auditor).\n\n" +
            "Aşağı-etibarlılıq (low-confidence) satış uyğunlaşdırmaları burada baxılır. Kamera " +
            "operatoru satışı əl ilə işçiyə bağlayır — nəticədə xal düzəlişi aparılır.\n\n" +
            "**Təhlükəsizlik:** SEC-001 — Kamera Nəzarətçisi rolu digər anti-fraud əməliyyatları " +
            "(dual-control, cərimə buraxılışı) yerinə yetirə bilməz.");

        Add("sync-conflicts", "Sync konfliktləri",
            "**Kim üçün:** Root.\n\n" +
            "1C ↔ KompasOS sinxronlaşdırmasında yaranan konflikt sətirləri. Root qərar verir: " +
            "1C tərəfi qalsın, yerli qalsın, ya birləşsin. Həll edilməmiş konflikt sales-review " +
            "növbəsinə çıxa bilməz.");

        Add("fine-management", "Cərimə idarəetməsi",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Cərimə qaydaları, batch buraxılış və nəşr (publish). Cərimə buraxılışı " +
            "(«Cərimə ver») və nəşr («Cərimələri filiallara göndər») icazələri Camera Operator-a heç vaxt " +
            "verilmir — vəzifə ayrılığı.");

        Add("monthly-reports", "Aylıq hesabatlar",
            "**Kim üçün:** «Hesabatları export et» səlahiyyəti olanlar (HR Admin, CEO, Root).\n\n" +
            "İki AYRI Excel faylı çıxarılır: «Davamiyyət» (norma/faktiki gün, off-day, qayıb) və " +
            "«Premiya və Cərimə» (satış, xal, cərimə tutulması). Fayllar QƏSDƏN birləşdirilmir — " +
            "cərimə əsas maaşdan deyil, premiyadan tutulur və bir sənəddə qarışsaydı mühasib " +
            "cəriməni maaşdan çıxara bilərdi.\n\n" +
            "Dövr «Tam Ay» və ya «Xüsusi aralıq» ola bilər; xüsusi aralıqda Root-un " +
            "`REPORT_RANGE_MAX_DAYS` həddi tətbiq olunur.\n\n" +
            "**Təhlükəsizlik:** cərimə fayla yalnız etiraz pəncərəsi bağlandıqda, qərarsız " +
            "etirazı olmadıqda və əvvəllər ixrac edilmədikdə düşür. «İxrac olundu» işarəsi " +
            "YALNIZ fayl diskə uğurla yazıldıqdan sonra qoyulur — əks halda cərimə " +
            "tutulmadan «tutulub» sayılardı.");

        Add("campaigns", "Kampaniya dövrləri",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Bonus/xal kampaniyalarının vaxt dövrləri. Hər 6 ayda bir xal balansı sıfırlanır " +
            "(system_limits: points_reset_period_months) — kampaniya bu dövrə üst-üstə düşməli " +
            "planlaşdırılır.");

        Add("manual-fine", "Manual cərimə",
            "**Kim üçün:** «Cərimə ver» səlahiyyəti olanlar — defolt olaraq YALNIZ Kamera Operatoru.\n\n" +
            "**Foto sübutu məcburidir.** Şəkil dərhal Drive-a getmir: lokal yükləmə " +
            "növbəsinə düşür və arxa fonda göndərilir — şəbəkə qopuq olsa da pozuntu " +
            "HƏMİN AN qeyd olunur. Cərimə isə şəkil Drive-a çatmayana qədər DƏRC EDİLMİR " +
            "(sübutsuz pul kəsintisi olmasin deyə).\n\n" +
            "Məbləğ müsbət olmalidir: sifir cərimə audit sətrini mənasiz, mənfi isə ödəniş edərdi.");

        Add("export-corrections", "Export düzəlişləri",
            "**Kim üçün:** «Export düzəlişini idarə et» səlahiyyəti olanlar (defolt: Root, CEO, HR Admin).\n\n" +
            "Aylıq tabeldəki bir səhvi düzəltmək üçün istifadə olunur. **Düzəliş davamiyyət " +
            "qeydinə YAZILMIR** — o, kamera-təsdiqli faktdır və bir kliklə dəyişdirilsə həmin " +
            "təsdiqin dəyəri sıfırlanardı. Düzəliş onun ÜSTÜNDƏ ayrıca sətirdir və yalnız " +
            "export anında tətbiq olunur; siyahıda köhnə və yeni dəyər həmişə yan-yana görünür.\n\n" +
            "**Səbəb məcburidir** (ən azı 10 simvol) — bu, bazadakı CHECK-in güzgüsüdür. " +
            "Müəllif, vaxt və səbəb audit izinə düşür.");

        Add("tasks", "Tapşırıqlar",
            "**Kim üçün:** filial lövhəsini «İşçi hesabatlarına bax», tapşırıq yaratmağı isə " +
            "«Tapşırıq təyin et» səlahiyyəti olanlar görür. İkisi ayrıdır: lövhəni görən hər kəs " +
            "iş verə bilməz.\n\n" +
            "«Yeni tapşırıq» filiala və ya konkret şəxsə iş yazır. Filial seçiləndə tapşırıq " +
            "həmin filialın MENECERİNƏ yazılır — sistem təxmini şəxs seçmir: menecer yoxdursa " +
            "və ya bir neçədirsə, əməliyyat dayanır və səbəb göstərilir.\n\n" +
            "«Mənim tapşırıqlarım» bölməsi səlahiyyət tələb etmir — orada yalnız sizə təyin " +
            "olunmuş işlər görünür.\n\n" +
            "**Təhlükəsizlik:** tapşırığı verən öz sübutunu özü təsdiqləyə bilməz; təsdiq ayrıca " +
            "səlahiyyətdir («Tapşırıq sübutunu təsdiqlə»).");

        Add("task-review", "Tapşırıq təsdiqi",
            "**Kim üçün:** «Tapşırıq sübutunu təsdiqlə» səlahiyyəti olanlar (Mağaza Meneceri, " +
            "HR Admin, CEO, Root).\n\n" +
            "Sübut göndərilmiş tapşırıqların növbəsi. Təsdiq tapşırığı bağlayır; rədd isə səbəb " +
            "tələb edir və icraçıya yenidən göndərmə imkanı açır — sübut silinmir, auditdə qalır.\n\n" +
            "**Təhlükəsizlik:** icraçı öz sübutunu təsdiqləyə/rədd edə bilməz (işçinin öz-düzəliş " +
            "sorğusu da daxil). Növbə filial kəsimindədir: menecer başqa filialın sübutunu görmür.");

        Add("branding", "Tenant brendinq",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Loqo, əsas rəng və mətn tərcümələri tenant səviyyəsində fərdiləşdirilir. Rəng " +
            "dəyişikliyi bütün aktiv sessiyalarda dərhal görünür.");

        Add("onboarding", "İlk-quraşdırma sihirbazı",
            "**Kim üçün:** İlk açılışda avtomatik.\n\n" +
            "Yeni instansiya üçün ilk Root istifadəçisi, mağaza və default mövqe yaradır. " +
            "Bu sihirbaz yalnız 1 dəfə işlədilir — tamamlandıqdan sonra yenidən açıla bilməz " +
            "(re-init üçün Recovery ekranı: Ctrl+Shift+K).");

        Add("staffing", "Ştat modeli",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Hər mağaza üçün hədəf işçi sayı (mövqe üzrə). Faktiki sayla müqayisə həftəlik " +
            "hesabatda göstərilir — kadr çatışmazlığı və ya artıqlığı avtomatik işarələnir.");

        Add("compliance", "Sənəd uyğunluğu",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Bütün işçilərin sənəd statusunun ümumi görünüşü: vaxtı keçən, yaxın günlərdə " +
            "bitəcək, yoxdur. Filtr ilə yalnız problemli işçilərə fokuslanmaq olar.");

        Add("overtime", "İş vaxtından artıq izləmə",
            "**Kim üçün:** HR Admin, Mağaza Meneceri, CEO, Root.\n\n" +
            "İşçilərin standart iş saatından artıq işlədikləri günlər avtomatik izlənilir. " +
            "Həddə çatanda Telegram-la bildiriş göndərilir; həftəlik icmal hesabatda əks olunur.");

        Add("pos-thresholds", "POS eşik-dəyərləri",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Rol üzrə POS əməliyyatı limitləri — məsələn, endirim faizinin maksimumu. Limitdən " +
            "yuxarı əməliyyat menecer təsdiqini tələb edir.");

        Add("audit", "Audit log baxıcısı",
            "**Kim üçün:** HR Admin (yalnız oxu), CEO, Root.\n\n" +
            "Sistemdə baş verən bütün mühüm hadisələr: giriş, rol dəyişikliyi, cərimə, plugin, " +
            "DB keçidi. Filter ilə aktor, tarix, hadisə növü üzrə axtarış olar.\n\n" +
            "**Təhlükəsizlik:** Audit yazısı silinə bilməz — yalnız oxunur.");

        Add("support-inbox", "Dəstək inbox-u",
            "**Kim üçün:** HR Admin, CEO, Root.\n\n" +
            "Telegram bot-u vasitəsilə gələn dəstək mesajları burada göstərilir. Cavab birbaşa " +
            "bot vasitəsilə göndərilir — konvertsiya ID-yə bağlıdır.");

        Add("dev-console", "Developer konsolu",
            "**Kim üçün:** Root (yalnız).\n\n" +
            "Test sorğuları, feature toggle-lar, cache təmizlənməsi kimi diaqnostika alətləri. " +
            "İstehsalatda ehtiyatla istifadə edin — bəzi əməliyyatlar dərhal effekt verir.");

        Add("dashboard-builder", "Dashboard qurucusu",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Drag-drop ilə fərdi dashboard-lar. Widget-lər KPI-lər, qrafiklər, siyahılardan " +
            "seçilə bilər. Dashboard konfiqurasiyası tenant səviyyəsində yadda saxlanır.");

        Add("digest-config", "Rəhbər icmalı konfiqurasiyası",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Həftəlik/aylıq idarəçi icmalı üçün metrikaların və alıcıların seçilməsi. Icmal " +
            "avtomatik e-mail və/və ya Telegram-la göndərilir.");

        Add("benchmark", "Çox-mağaza benchmark",
            "**Kim üçün:** CEO, Root.\n\n" +
            "Mağazaları KPI-lər üzrə (satış, davamiyyət, cərimə) müqayisə edir. Rənqli xəritə " +
            "problemli mağazaları dərhal göstərir.");

        Add("plugin-wizard", "Plugin quraşdırma sihirbazı",
            "**Kim üçün:** Root (ROOT_ONLY hardlock).\n\n" +
            "3 addımlı proses: paket seçimi → manifest baxışı → imza yoxlanışı və Root " +
            "təsdiqi. HMAC-SHA256 imza yoxlanışından keçməyən paketlər sistemə heç bir sətir " +
            "yazmır.\n\n" +
            "**Təhlükəsizlik:** Quraşdırılan plugin PENDING_APPROVAL doğulur — aktivləşdirmə " +
            "ayrıca kliklə (Plugin idarəetməsi) gedir. «Bir kliklə həm quraşdır, həm işə sal» " +
            "qadağandır.");

        return t;
    }
}
