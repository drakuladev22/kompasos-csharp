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
    /// Yaradılacaq işçilərin şablonu. Rol paylanması QƏSDƏN qeyri-bərabərdir: real
    /// şəbəkədə satıcı çox, menecer az olur — bərabər paylanma filial izolyasiyası
    /// testlərini asanlaşdırar və qüsuru gizlədərdi.
    /// </summary>
    private static readonly (string Code, string First, string Last, string User)[] Plan =
    {
        ("MAGAZA_MENECERI",    "Qa", "Menecer2",  "qa.menecer2"),
        ("MAGAZA_MENECERI",    "Qa", "Menecer3",  "qa.menecer3"),
        ("KAMERA_NEZARETCISI", "Qa", "Kamera2",   "qa.kamera2"),
        ("SATICI",             "Qa", "Satici2",   "qa.satici2"),
        ("SATICI",             "Qa", "Satici3",   "qa.satici3"),
        ("SATICI",             "Qa", "Satici4",   "qa.satici4"),
        ("SATICI",             "Qa", "Satici5",   "qa.satici5"),
        ("SATICI",             "Qa", "Satici6",   "qa.satici6"),
        ("SATICI",             "Qa", "Satici7",   "qa.satici7"),
        ("SATICI",             "Qa", "Satici8",   "qa.satici8"),
        ("SATICI",             "Qa", "Satici9",   "qa.satici9"),
        ("HR_ADMIN",           "Qa", "Hr2",       "qa.hr2"),
    };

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

        var storeCursor = 0;
        foreach (var person in Plan)
        {
            if (current >= target) break;

            if (!positions.TryGetValue(person.Code, out var position))
            {
                Say($"    ATLANDI «{person.User}»: «{person.Code}» vəzifəsi kataloqda yoxdur.");
                continue;
            }

            var already = await employees.GetByUsernameAsync(_tenantId, person.User, ct).ConfigureAwait(false);
            if (already is not null)
            {
                Say($"    var: {person.User}");
                continue;
            }

            // Filiallar NÖVBƏ ilə paylanır — bütün yeni işçi bir filiala düşsəydi,
            // filial izolyasiyası testi (ADDIM 3) boş yerə yaşıl olardı.
            var store = stores[storeCursor++ % stores.Count];

            try
            {
                var draft = new EmployeeDraft(
                    Guid.NewGuid(), position,
                    new EmployeeName(person.First, person.Last),
                    StoreId: store.Id,
                    Username: person.User,
                    NotificationEmail: person.User + "@kompasos.test",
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
                Say($"    ALINMADI «{person.User}»: {Short(ex)}");
            }
        }

        var final = await CountEmployeesAsync(scope, ct).ConfigureAwait(false);
        Say(string.Empty);
        Say($"NƏTİCƏ: {stores.Count} filial, {final} işçi.");
        if (final < target)
            Say($"XƏBƏRDARLIQ: hədəf {target} işçiyə çatılmadı — səbəblər yuxarıdadır.");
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
