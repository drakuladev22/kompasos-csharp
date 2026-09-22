using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// QA ŞİRKƏTİNİ HƏDƏF ÖLÇÜSÜNƏ GENİŞLƏNDİRİR — yalnız ÇATIŞMAYANI yaradır.
///
/// <para>
/// <b>Niyə xam SQL deyil.</b> <c>INSERT</c> ilə doldurmaq trigger-ləri, RBAC qapılarını
/// və domen invariantlarını YAN KEÇƏRDİ — yəni test datası məhsulun heç vaxt yarada
/// bilməyəcəyi formada olardı və testlər yalan təhlükəsizlik verərdi. Bu seeder məhsulun
/// ÖZ use-case-lərini çağırır (<see cref="StoreManagementUseCase"/>,
/// <see cref="UserManagementUseCase"/>), deməli doldurma özü də həmin yolların testidir.
/// Eyni səbəb <c>installer/migrations/016</c>-da da yazılıb.
/// </para>
///
/// <para>
/// <b>İDEMPOTENT.</b> Mövcud filial/işçi TOXUNULMUR: ad (filial) və istifadəçi adı (işçi)
/// üzrə mövcudluq yoxlanılır, yalnız çatışan sətir yaradılır. Təkrar qaçış heç nə
/// dəyişmir — sahibin tələbi məhz budur («çatışmayanları əlavə et»).
/// </para>
///
/// <para>
/// <b>ŞİRKƏT ID-Sİ MƏCBURİDİR</b> (çağıran tərəfdə yoxlanılır). Defolt qoyulsaydı alət
/// təsadüfən müştərinin real şirkətinə yaza bilərdi — geri qaytarıla bilməyən səhv.
/// </para>
/// </summary>
public sealed class QaDatasetSeeder
{
    private readonly IServiceProvider _sp;
    private readonly Guid _tenantId;
    private readonly StringBuilder _log = new();

    public QaDatasetSeeder(IServiceProvider sp, Guid tenantId)
    {
        _sp = sp ?? throw new ArgumentNullException(nameof(sp));
        _tenantId = tenantId;
    }

    /// <summary>QA hesablarının PIN-i və şifrəsi — hamısında eynidir, kiosk axını qaçsın deyə.</summary>
    private const string QaPassword = "QaTest2026!";
    private const string QaPin = "1234";

    public string Report => _log.ToString();

    private void Say(string line)
    {
        _log.AppendLine(line);
        Serilog.Log.Information("QA_SEED {Line}", line);
    }

    private T Use<T>() where T : notnull => _sp.GetRequiredService<T>();

    /// <summary>
    /// <paramref name="targetStores"/> filial və <paramref name="targetEmployees"/> işçi
    /// olana qədər çatışanı yaradır.
    /// </summary>
    public async Task RunAsync(Guid ceoId, int targetStores, int targetEmployees, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(_tenantId);
        var employees = Use<IEmployeeRepository>();

        var ceo = await employees.GetByIdAsync(_tenantId, ceoId, ct).ConfigureAwait(false);
        if (ceo is null)
        {
            Say($"DAYANDI: CEO tapılmadı ({ceoId}).");
            return;
        }

        Say($"Hədəf: {targetStores} filial, {targetEmployees} işçi. Şirkət: {_tenantId}");
        Say(string.Empty);

        var stores = await EnsureStoresAsync(scope, ceoId, targetStores, ct).ConfigureAwait(false);
        Say(string.Empty);
        await EnsureEmployeesAsync(scope, ceo, stores, targetEmployees, ct).ConfigureAwait(false);
        Say(string.Empty);
        await EnrollFacesAsync(scope, ct).ConfigureAwait(false);
        Say(string.Empty);
        await AssignCameraOperatorStoresAsync(scope, ceoId, stores, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────── FİLİALLAR ───────────────────────────────

    private async Task<IReadOnlyList<(Guid Id, string Name)>> EnsureStoresAsync(
        TenantScope scope, Guid ceoId, int target, CancellationToken ct)
    {
        var storesUc = Use<StoreManagementUseCase>();
        var existing = (await storesUc.ListAsync(scope, ceoId, includeInactive: false, ct).ConfigureAwait(false))
            .Select(s => (s.Id, s.Name))
            .ToList();

        Say($"FİLİAL — mövcud {existing.Count}, hədəf {target}");
        foreach (var s in existing) Say($"    var: {s.Name}");

        // Adlar SIRA ilə gedir: təkrar qaçışda eyni ad yenidən yaradılmır.
        // Kod + ad cütü: `CreateAsync` hər ikisini ayrıca istəyir (kod unikal açardır).
        var wanted = new (string Code, string Name)[]
        {
            ("QA-MERKEZ", "QA Mərkəz"), ("QA-F1", "QA Filial 1"), ("QA-F2", "QA Filial 2"),
            ("QA-F3", "QA Filial 3"),   ("QA-F4", "QA Filial 4"), ("QA-F5", "QA Filial 5"),
        };

        var index = 0;
        while (existing.Count < target && index < wanted.Length)
        {
            var (code, name) = wanted[index++];
            if (existing.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))) continue;

            try
            {
                var created = await storesUc
                    .CreateAsync(scope, ceoId, code, name, brand: "KompasOS",
                        address: $"{name} ünvanı", timezone: "Asia/Baku", ct: ct)
                    .ConfigureAwait(false);
                existing.Add((created.Id, created.Name));
                Say($"    YARADILDI: {created.Name}");
            }
            catch (Exception ex)
            {
                Say($"    ALINMADI «{name}»: {Short(ex)}");
            }
        }

        if (existing.Count < target)
            Say($"    XƏBƏRDARLIQ: {existing.Count}/{target} — ad siyahısı tükəndi.");

        return existing;
    }

    // ─────────────────────────────── İŞÇİLƏR ───────────────────────────────

    /// <summary>
    /// HƏR FİLİAL ÜÇÜN tam rol dəsti qurur.
    ///
    /// <para>
    /// <b>Niyə düz siyahı deyil (dəyişdirildi 2026-09-22).</b> Əvvəl sabit 12 sətirlik
    /// siyahı filiallara NÖVBƏ ilə paylanırdı. 3 filialda bu, cəmi BİR kamera
    /// nəzarətçisi verirdi — yəni «kamera nəzarətçisi təsdiqləyir» axını yalnız bir
    /// filialda sınana bilirdi, qalan ikisində addım «bu filialda belə rol yoxdur» deyə
    /// ATLANIRDI. Atlanan addım hesabatda uğursuzluq kimi görünmür, yəni qüsur yaşıl
    /// nəticənin altında gizlənirdi. İndi dəst filial BAŞINA qurulur.
    /// </para>
    /// </summary>
    private static List<(string Code, string User, string First, string Last, int StoreIndex)>
        BuildPlan(int storeCount, int target)
    {
        var plan = new List<(string, string, string, string, int)>();

        for (var s = 0; s < storeCount; s++)
        {
            var n = s + 1;
            plan.Add(("MAGAZA_MENECERI",    $"qa.menecer{n}", "Qa", $"Menecer{n}", s));
            plan.Add(("KAMERA_NEZARETCISI", $"qa.kamera{n}",  "Qa", $"Kamera{n}",  s));

            // Filial başına ÜÇ satıcı: növbə dəyişikliyi, fasilə növbələşməsi və
            // «menecer bir satıcıya tapşırıq verir, digəri GÖRMÜR» yoxlaması üçün minimum.
            for (var i = 1; i <= 3; i++)
                plan.Add(("SATICI", $"qa.satici{n}{i}", "Qa", $"Satici{n}{i}", s));
        }

        // MƏRKƏZİ rollar — filiala bağlı deyil, lakin `store_id` sxem tələbidir, ona görə
        // BİRİNCİ filiala bağlanır. Səlahiyyət filialdan deyil, VƏZİFƏDƏN gəlir, yəni bu
        // bağlama HR-ın bütün filialları görməsinə mane olmamalıdır — mane olursa, bu
        // özü tapıntıdır və ssenari onu göstərəcək.
        plan.Add(("HR_ADMIN", "qa.hr1",    "Qa", "Hr1",    0));
        plan.Add(("ADMIN",    "qa.admin1", "Qa", "Admin1", 0));

        // Hədəf say rol dəstindən BÖYÜKdürsə qalanı satıcı ilə doldurulur. Rol dəsti
        // HƏMİŞƏ tamdır — hədəf onu KƏSMİR, çünki natamam dəst yuxarıdakı gizli-atlama
        // problemini geri gətirərdi.
        var extra = 1;
        while (plan.Count < target && storeCount > 0)
        {
            plan.Add(("SATICI", $"qa.elave{extra}", "Qa", $"Elave{extra}", extra % storeCount));
            extra++;
        }

        return plan;
    }

    private async Task EnsureEmployeesAsync(
        TenantScope scope, Employee ceo,
        IReadOnlyList<(Guid Id, string Name)> stores, int target, CancellationToken ct)
    {
        var employees = Use<IEmployeeRepository>();
        var users = Use<UserManagementUseCase>();
        var hasher = Use<IPinHasher>();
        var positions = await LoadPositionsAsync(ct).ConfigureAwait(false);

        var current = await CountEmployeesAsync(scope, ct).ConfigureAwait(false);
        Say($"İŞÇİ — mövcud {current}, hədəf {target}");

        if (stores.Count == 0)
        {
            Say("    DAYANDI: filial yoxdur, işçi bağlana bilməz.");
            return;
        }

        foreach (var person in BuildPlan(stores.Count, target))
        {
            if (!positions.TryGetValue(person.Code, out var position))
            {
                Say($"    ATLANDI «{person.User}»: «{person.Code}» vəzifəsi kataloqda yoxdur.");
                continue;
            }

            var store = stores[person.StoreIndex % stores.Count];
            var username = person.User;

            var already = await employees.GetByUsernameAsync(_tenantId, username, ct).ConfigureAwait(false);
            if (already is not null)
            {
                // MƏRKƏZİ rollar (HR, Admin) filiala BAĞLI DEYİL — onlar üçün yer
                // uyğunsuzluğu qüsur deyil, ona görə yoxlama yalnız filial-səviyyəli
                // rollara tətbiq olunur.
                if (IsCentral(person.Code) || already.StoreId == store.Id)
                {
                    Say($"    var: {username}");
                    continue;
                }

                // YER YOXLAMASI — yalnız adın mövcudluğuna baxmaq AZDIR.
                //
                // Köhnə seeder sxemində `qa.kamera2` «ikinci kamera nəzarətçisi» demək idi;
                // yeni sxemdə eyni ad «ikinci FİLİALIN nəzarətçisi» deməkdir. Ad üst-üstə
                // düşdüyü üçün slot DOLU sayılırdı, halbuki hesab BAŞQA filialdadır —
                // nəticədə həmin filial o rolsuz qalırdı və ssenari addımı «bu filialda
                // belə rol yoxdur» deyə SÜKUTLA atlanırdı. Ölçüldü 2026-09-22: `qa.kamera2`
                // «QA İkinci Mağaza» yerinə «QA Mərkəz»də idi.
                Say($"    YERİ SƏHV «{username}» — başqa filialdadır, bu filiala məxsus hesab yaradılır.");
                username = $"{person.User}.f{person.StoreIndex + 1}";

                if (await employees.GetByUsernameAsync(_tenantId, username, ct).ConfigureAwait(false) is not null)
                {
                    Say($"    var: {username}");
                    continue;
                }
            }

            try
            {
                var draft = new EmployeeDraft(
                    Guid.NewGuid(), position,
                    new EmployeeName(person.First, person.Last),
                    StoreId: store.Id,
                    Username: username,
                    NotificationEmail: username + "@kompasos.test",
                    HireDate: DateOnly.FromDateTime(DateTime.UtcNow));

                var created = await users.CreateEmployeeAsync(
                    _tenantId, ceo, draft,
                    initialPasswordHash: hasher.Hash(QaPassword),
                    initialPinHash: hasher.Hash(QaPin), ct).ConfigureAwait(false);

                current++;
                Say($"    YARADILDI: {created.FullName} · {person.Code} · {store.Name}");
            }
            catch (Exception ex)
            {
                Say($"    ALINMADI «{username}»: {Short(ex)}");
            }
        }

        var final = await CountEmployeesAsync(scope, ct).ConfigureAwait(false);
        Say(string.Empty);
        Say($"NƏTİCƏ: {stores.Count} filial, {final} işçi.");
    }

    /// <summary>
    /// MƏRKƏZİ rol — filiala bağlı deyil, ona görə yer uyğunsuzluğu onlarda qüsur sayılmır.
    /// </summary>
    private static bool IsCentral(string code) =>
        code is "HR_ADMIN" or "ADMIN" or "CEO" or "ROOT";

    // ──────────────────── KAMERA NƏZARƏTÇİSİ → FİLİALLAR ────────────────────

    /// <summary>
    /// Kamera nəzarətçilərinə filial təyin edir — MƏHSULUN ÖZ use-case-i ilə.
    ///
    /// <para>
    /// <b>Əvvəl burada xam <c>INSERT</c> var idi</b> və o, sinifin öz qaydasından
    /// (bax sinif başlığı) qəsdli istisna kimi işarələnmişdi: məhsulda yazı yolu
    /// ÜMUMİYYƏTLƏ yox idi. <see cref="CameraOperatorAssignmentUseCase"/> əlavə olunandan
    /// sonra istisnanın səbəbi qalmadı — indi seeder də hamı kimi məhsulun qapısından
    /// keçir, yəni doldurma özü həm də RBAC və audit yolunun testidir.
    /// </para>
    ///
    /// <para>
    /// <b>Paylanma:</b> hər nəzarətçi filialların ardıcıl ÜÇÜNÜ alır (sahibin tələbi:
    /// «hər kamera nəzarətçisi 3-4 filialın işçilərinə baxacaq»). Başlanğıc nöqtəsi
    /// nəzarətçiyə görə sürüşür, yəni 4 filialda hər nəzarətçi üçün MÜTLƏQ bir görünməyən
    /// filial qalır — «təyin olunanı görür, olunmayanı GÖRMÜR» ikisi də sınana bilsin.
    /// </para>
    /// </summary>
    private async Task AssignCameraOperatorStoresAsync(
        TenantScope scope, Guid ceoId,
        IReadOnlyList<(Guid Id, string Name)> stores, CancellationToken ct)
    {
        if (stores.Count == 0)
        {
            Say("KAMERA TƏYİNATI: filial yoxdur — ATLANDI.");
            return;
        }

        var directory = _sp.GetService<IEmployeeDirectory>();
        var assignment = _sp.GetService<CameraOperatorAssignmentUseCase>();

        if (directory is null || assignment is null)
        {
            Say("KAMERA TƏYİNATI: port qeydiyyatdan keçməyib — ATLANDI.");
            return;
        }

        var operators = (await directory.ListActiveAsync(scope, ct).ConfigureAwait(false))
            .Where(e => e.Role == SystemRole.CameraOperator)
            .OrderBy(e => e.Id)          // sabit sıra — təkrar qaçışda eyni paylanma
            .ToList();

        if (operators.Count == 0)
        {
            Say("KAMERA TƏYİNATI: nəzarətçi yoxdur — ATLANDI.");
            return;
        }

        var perOperator = Math.Min(3, stores.Count);

        for (var k = 0; k < operators.Count; k++)
        {
            var op = operators[k];
            var chosen = new List<(Guid Id, string Name)>();

            for (var i = 0; i < perOperator; i++)
                chosen.Add(stores[(k + i) % stores.Count]);

            try
            {
                var result = await assignment.ReplaceAsync(
                    scope, ceoId, op.Id, chosen.Select(s => s.Id).ToArray(), ct)
                    .ConfigureAwait(false);

                if (result.Outcome != CameraAssignmentOutcome.Ok)
                {
                    Say($"    ALINMADI (kamera) {op.FullName}: {result.Outcome}");
                    continue;
                }

                var unseen = stores.Count - chosen.Count;
                Say($"    {op.FullName}: {string.Join(", ", chosen.Select(s => s.Name))} "
                    + $"({unseen} filial GÖRÜNMÜR)");
            }
            catch (Exception ex)
            {
                Say($"    ALINMADI (kamera) {op.FullName}: {Short(ex)}");
            }
        }

        Say($"KAMERA TƏYİNATI: {operators.Count} nəzarətçi, hər birinə {perOperator} filial.");
    }

    // ─────────────────────────── ÜZ QEYDİYYATI ───────────────────────────

    /// <summary>
    /// ÜZ QEYDİYYATINI SİMULYASİYA EDİR — real kamera və ONNX modeli olmadan.
    ///
    /// <para>
    /// <b>Niyə sintetik vektor qəbul ediləndir.</b> <c>FaceEncoder</c> model faylları
    /// olmadıqda <c>IsReady=false</c> qaytarır (CLAUDE.md §4 «möhtəşəm deqradasiya»),
    /// yəni REAL embedding çıxarıla bilmir. Lakin qeydiyyatın SAXLANMA yolu — AES-256-GCM
    /// şifrələmə, AAD bağlaması, <c>face_enrolled_at</c> ilə eyni anda yazılma, RLS
    /// süzgəci — modeldən ASILI DEYİL və məhz o yol sınanmalıdır. Model gələndə dəyişən
    /// yalnız vektorun MƏNBƏYİ olacaq, saxlanma yolu yox.
    /// </para>
    /// </summary>
    private async Task EnrollFacesAsync(TenantScope scope, CancellationToken ct)
    {
        var writer = _sp.GetService<IFaceEnrollmentWriter>();
        var directory = _sp.GetService<IEmployeeDirectory>();

        if (writer is null || directory is null)
        {
            Say("ÜZ QEYDİYYATI: port qeydiyyatdan keçməyib — ATLANDI.");
            return;
        }

        var rows = await directory.ListActiveAsync(scope, ct).ConfigureAwait(false);
        int created = 0, existed = 0, failed = 0;

        foreach (var row in rows)
        {
            try
            {
                // Mövcud qeydiyyat ƏZİLMİR: təkrar qaçış real enrollment-i silsəydi,
                // seeder «idempotent» olmaqdan çıxar və data itkisi mənbəyi olardı.
                if (await writer.GetEnrolledAtAsync(scope, row.Id, ct).ConfigureAwait(false) is not null)
                {
                    existed++;
                    continue;
                }

                await writer
                    .SaveAsync(scope, row.Id, SyntheticEmbedding(row.Id), DateTimeOffset.UtcNow, ct)
                    .ConfigureAwait(false);
                created++;
            }
            catch (Exception ex)
            {
                failed++;
                Say($"    ALINMADI (üz) {row.Id}: {Short(ex)}");
            }
        }

        Say($"ÜZ QEYDİYYATI: yeni {created}, əvvəldən var {existed}, alınmadı {failed}.");
    }

    /// <summary>
    /// İşçi ID-sindən DETERMİNİSTİK 512-ölçülü vahid vektor.
    ///
    /// <para>
    /// Determinizm zəruridir: təkrar qaçışda eyni işçi eyni vektoru alır, yəni «üz uyğun
    /// gəldi» nəticəsi qaçışdan-qaçışa dəyişmir. Fərqli işçilər fərqli toxum alır, yəni
    /// iki işçinin vektoru üst-üstə düşmür və «başqasının üzü ilə giriş» testi mənalı olur.
    /// </para>
    /// </summary>
    private static float[] SyntheticEmbedding(Guid employeeId)
    {
        var bytes = employeeId.ToByteArray();
        var rng = new Random(BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, 8));

        var vector = new float[512];   // ArcFace ölçüsü — bax `FaceEncoder` başlığı
        double sumOfSquares = 0;

        for (var i = 0; i < vector.Length; i++)
        {
            var value = rng.NextDouble() * 2 - 1;
            vector[i] = (float)value;
            sumOfSquares += value * value;
        }

        // L2 normallaşdırma: ArcFace vektorları VAHİD uzunluqdadır və kosinus oxşarlığı
        // məhz bunu fərz edir. Normallaşdırmasaq hədd müqayisəsi sürüşərdi və sintetik
        // data real davranışdan fərqli nəticə verərdi.
        var norm = Math.Sqrt(sumOfSquares);
        if (norm > 1e-9)
            for (var i = 0; i < vector.Length; i++)
                vector[i] = (float)(vector[i] / norm);

        return vector;
    }

    private async Task<int> CountEmployeesAsync(TenantScope scope, CancellationToken ct)
    {
        var directory = _sp.GetService<IEmployeeDirectory>();
        if (directory is null) return 0;
        var rows = await directory.ListActiveAsync(scope, ct).ConfigureAwait(false);
        return rows.Count;
    }

    private async Task<Dictionary<string, Position>> LoadPositionsAsync(CancellationToken ct)
    {
        var repo = _sp.GetService<IPositionRepository>();
        var map = new Dictionary<string, Position>(StringComparer.OrdinalIgnoreCase);
        if (repo is null) return map;

        foreach (var p in await repo.ListForTenantAsync(TenantScope.Create(_tenantId), ct).ConfigureAwait(false))
            map[p.Code] = p;

        return map;
    }

    private static string Short(Exception ex)
    {
        var text = ex.GetBaseException().Message.Split('\n', '\r').FirstOrDefault()?.Trim() ?? ex.GetType().Name;
        return text.Length > 140 ? text[..140] + "…" : text;
    }
}
