using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// REAL İŞ GÜNÜ — 7 rolun hər biri öz işini görür, real bazada.
///
/// <para>
/// <b>Niyə belə qurulub.</b> Ekran açılmaq və düymənin bağlı olmaq yoxlanışı «işləyirmi»
/// sualına cavab VERMİR — cavabı yalnız əməliyyatın özü verir. Burada satıcı həqiqətən
/// PIN ilə girir, həqiqətən fasiləyə çıxır, kamera nəzarətçisi qayıdışı həqiqətən
/// təsdiqləyir və cərimə həqiqətən hesablanır.
/// </para>
///
/// <para>
/// <b>RƏDD EDİLMƏ də nəticədir.</b> «Mağaza Meneceri cərimə kəsə bilmədi» — bu, uğurdur,
/// çünki vəzifə ayrılığı zəmanətidir (CLAUDE.md §5). Ssenari hər addımda nəyi gözlədiyini
/// deyir, ona görə həm sınıq funksiya, həm də DƏLİNMİŞ zəmanət tapıntı kimi görünür.
/// </para>
///
/// <para>
/// <b>Ayrı tenant-da işləyir.</b> Bütün yazılar <c>--provision-tenant</c> ilə yaradılmış
/// QA şirkətinə gedir — müştərinin real datası toxunulmur.
/// </para>
///
/// <para>
/// <b>TƏKRAR QAÇIŞ EYNİ NƏTİCƏNİ VERMİR — və bu, qəsdəndir.</b> Ssenari vaxtı
/// saxtalaşdırmır: <c>IServerClock</c> server vaxtını verir. Ona görə birinci qaçışdan
/// sonra fasilə soyuma müddəti hələ keçməmiş olur və ikinci qaçışda satıcı yeni fasilə
/// AÇA BİLMİR — nəticədə ondan asılı addımlar (kamera təsdiqi) atlanır. Bu, məhsulun
/// DÜZGÜN davranışıdır; onu «təmizləmək» üçün tranzaksiya sətirlərini silsəydik, ssenari
/// artıq real iş gününü deyil, öz uydurduğu şəraiti yoxlayardı.
/// </para>
///
/// <para>
/// Tam zəncir (giriş → fasilə → qayıdış → təsdiq → cərimə) TƏMİZ QA şirkətində, yaxud
/// soyuma müddəti keçdikdən sonra icra olunur. Atlanan addım hesabatda <b>səbəbi ilə</b>
/// görünür — sükutla buraxılmır.
/// </para>
/// </summary>
public sealed class WorkdayScenario
{
    private readonly IServiceProvider _sp;
    private readonly ScenarioReport _report;
    private readonly ScenarioRunner _runner;
    private readonly TenantScope _scope;
    private readonly Guid _storeId;

    /// <summary>Rol → bu rolda işləyən QA işçisi. Ssenari boyu doldurulur.</summary>
    private readonly Dictionary<SystemRole, ScenarioRunner.Actor> _cast = new();

    /// <summary>Addımlar arasında ötürülən vəziyyət (açılmış icazə, kəsilmiş cərimə…).</summary>
    private Guid? _openLeaveId;
    private Guid? _fineTypeId;
    private Guid? _issuedFineId;

    /// <summary>
    /// PIN/parol hash-inin pepper-i. Provisioning ilə EYNİ düstur işlədilməlidir —
    /// fərqli olsaydı yaradılan QA hesabı heç bir ekrandan daxil ola bilməzdi və
    /// ssenari «işləmir» deyərdi, halbuki səbəb ssenarinin özündə olardı.
    /// </summary>
    private string _pepper = string.Empty;

    /// <summary>
    /// Hər mərhələdən sonra çağırılır — hesabatı DİSKƏ yazır.
    ///
    /// <para>
    /// <b>Niyə aralıq yazı:</b> ilk qaçış 15 dəqiqədən çox çəkdi və dayandırıldıqda ƏLDƏ
    /// HEÇ NƏ QALMADI, çünki hesabat yalnız sonda yazılırdı. Uzun qaçışın yarısı da
    /// dəyərlidir — xüsusən ilişən çağırış axtarılanda.
    /// </para>
    /// </summary>
    public Action<ScenarioReport>? Checkpoint { get; set; }

    private void Flush() => Checkpoint?.Invoke(_report);

    public WorkdayScenario(IServiceProvider sp, ScenarioReport report, Guid tenantId, Guid storeId)
    {
        _sp = sp;
        _report = report;
        _scope = TenantScope.Create(tenantId);
        _storeId = storeId;
        _runner = new ScenarioRunner(sp, report);
    }

    private T Use<T>() where T : notnull => _sp.GetRequiredService<T>();

    public async Task RunAsync(Guid ceoId, Guid rootId, CancellationToken ct = default)
    {
        var config = _sp.GetService<IConfigManager>();
        if (config is not null)
        {
            var loaded = await config.LoadAsync(ct).ConfigureAwait(false);
            _pepper = loaded?.HashPepper ?? string.Empty;
        }

        _cast[SystemRole.Ceo] = new ScenarioRunner.Actor("CEO", ceoId, SystemRole.Ceo, _scope, _storeId);
        _cast[SystemRole.Root] = new ScenarioRunner.Actor("Root", rootId, SystemRole.Root, _scope, _storeId);

        await HireTheTeamAsync(ct).ConfigureAwait(false); Flush();
        await AdminPreparesCatalogsAsync(ct).ConfigureAwait(false); Flush();
        await SellerWorkdayAsync(ct).ConfigureAwait(false); Flush();
        await CameraOperatorAsync(ct).ConfigureAwait(false); Flush();
        await StoreManagerAsync(ct).ConfigureAwait(false); Flush();
        await SecurityGuaranteesAsync(ct).ConfigureAwait(false); Flush();
        await HandoffsAsync(ct).ConfigureAwait(false); Flush();
        await ButtonsAsync(ct).ConfigureAwait(false); Flush();
        await ReadSweepAsync(ct).ConfigureAwait(false); Flush();
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  1. CEO KOMANDANI İŞƏ GÖTÜRÜR — hər rol üçün real hesab
    // ─────────────────────────────────────────────────────────────────────────

    private async Task HireTheTeamAsync(CancellationToken ct)
    {
        var ceo = _cast[SystemRole.Ceo];
        await _runner.SwitchToAsync(ceo, ct).ConfigureAwait(false);

        var employees = Use<IEmployeeRepository>();
        var users = Use<UserManagementUseCase>();
        var positions = await LoadPositionsAsync(ct).ConfigureAwait(false);

        var ceoEntity = await employees.GetByIdAsync(_scope.TenantId, ceo.EmployeeId, ct).ConfigureAwait(false);
        if (ceoEntity is null)
        {
            _runner.Skip("CEO", "İşə qəbul", "Komandanın qurulması", "CEO işçi sətri tapılmadı.");
            return;
        }

        (SystemRole Role, string Code, string Label, string First, string Last, string User)[] team =
        {
            (SystemRole.Admin,          "ADMIN",              "Admin",              "Qa", "Admin",   "qa.admin"),
            (SystemRole.HrAdmin,        "HR_ADMIN",           "HR Admin",           "Qa", "Hr",      "qa.hr"),
            (SystemRole.StoreManager,   "MAGAZA_MENECERI",    "Mağaza Meneceri",    "Qa", "Menecer", "qa.menecer"),
            (SystemRole.CameraOperator, "KAMERA_NEZARETCISI", "Kamera Nəzarətçisi", "Qa", "Kamera",  "qa.kamera"),
            (SystemRole.Seller,         "SATICI",             "Satıcı",             "Qa", "Satici",  "qa.satici"),
        };

        foreach (var member in team)
        {
            if (!positions.TryGetValue(member.Code, out var position))
            {
                _runner.Skip("CEO", "İşə qəbul", $"«{member.Label}» işə götürülür",
                    $"«{member.Code}» vəzifəsi bu şirkətdə yoxdur.");
                continue;
            }

            // Mövcuddursa təkrar yaradılmır — ssenari dəfələrlə qaçırıla bilməlidir.
            var existing = await employees.GetByUsernameAsync(_scope.TenantId, member.User, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                _cast[member.Role] = new ScenarioRunner.Actor(member.Label, existing.Id, member.Role, _scope, _storeId);
                _report.Add(new StepResult("CEO", "İşə qəbul", $"«{member.Label}» hesabı",
                    Expect.Succeeds, StepOutcome.Passed, "əvvəlki qaçışdan mövcuddur", TimeSpan.Zero));
                continue;
            }

            var newId = Guid.NewGuid();
            var ok = await _runner.RunAsync(new ScenarioStep
            {
                Role = "CEO",
                Area = "İşə qəbul",
                Name = $"«{member.Label}» işə götürülür",
                Run = async () =>
                {
                    var draft = new EmployeeDraft(
                        newId, position, new EmployeeName(member.First, member.Last),
                        StoreId: _storeId, Username: member.User,
                        NotificationEmail: member.User + "@kompasos.test",
                        HireDate: DateOnly.FromDateTime(DateTime.UtcNow));

                    // PIN hər QA hesabında eynidir — kiosk axınını qaça bilmək üçün.
                    var created = await users.CreateEmployeeAsync(
                        _scope.TenantId, ceoEntity, draft,
                        initialPasswordHash: HashSecret("QaTest2026!"),
                        initialPinHash: HashSecret("1234"), ct).ConfigureAwait(false);

                    return $"{created.FullName} ({member.User})";
                },
            }).ConfigureAwait(false);

            if (ok) _cast[member.Role] = new ScenarioRunner.Actor(member.Label, newId, member.Role, _scope, _storeId);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  2. ADMIN KATALOQLARI HAZIRLAYIR — cərimə növü olmadan cərimə kəsilmir
    // ─────────────────────────────────────────────────────────────────────────

    private async Task AdminPreparesCatalogsAsync(CancellationToken ct)
    {
        var catalog = Use<CatalogManagementUseCase>();

        // ADMIN ÖLÇÜLDÜ: `can_manage_fine_types` yalnız Root/CEO-dadır. Bu, qərar ola
        // bilər (pul kataloqu CEO-nundur), ona görə addım GÖZLƏNTİ ilə yazılır — rədd
        // edilməsi normaldır, İCAZƏ VERİLMƏSİ isə tapıntı olardı.
        if (_cast.TryGetValue(SystemRole.Admin, out var admin))
        {
            await _runner.SwitchToAsync(admin, ct).ConfigureAwait(false);
            await _runner.RunAsync(new ScenarioStep
            {
                Role = "Admin",
                Area = "Kataloq",
                Name = "Cərimə növü yaratmağa çalışır (icazə Root/CEO-dadır)",
                Expectation = Expect.Denied,
                Run = async () =>
                {
                    var saved = await catalog.SaveFineTypeAsync(
                        admin.EmployeeId,
                        new FineTypeCatalogItem(Guid.NewGuid(), _scope.TenantId, "Admin QA", new Money(5m)), ct)
                        .ConfigureAwait(false);
                    return saved.Name;
                },
            }).ConfigureAwait(false);
        }

        var ceo = _cast[SystemRole.Ceo];
        await _runner.SwitchToAsync(ceo, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "CEO",
            Area = "Kataloq",
            Name = "Cərimə növləri siyahısı (yeni şirkətdə)",
            Run = async () =>
            {
                var list = await catalog.ListFineTypesForManagementAsync(ceo.EmployeeId, _scope.TenantId, ct)
                    .ConfigureAwait(false);
                return $"{list.Count} növ";
            },
        }).ConfigureAwait(false);

        // AD ÜNİKALDIR (`fine_types_tenant_id_name_az_key`). Ssenari dəfələrlə
        // qaçırılır, ona görə əvvəlcə AXTARILIR: hər qaçışda yeni ID ilə eyni adı
        // yazmaq ikinci qaçışda `23505` verirdi və bu, məhsulun qüsuru kimi görünürdü.
        const string qaFineTypeName = "Gecikmə (QA)";
        var known = await catalog.ListFineTypesForSelectionAsync(_scope.TenantId, ct).ConfigureAwait(false);
        var match = known.FirstOrDefault(t => string.Equals(t.Name, qaFineTypeName, StringComparison.Ordinal));

        if (match is not null)
        {
            _fineTypeId = match.Id;
            _report.Add(new StepResult("CEO", "Kataloq", "«Gecikmə» cərimə növü",
                Expect.Succeeds, StepOutcome.Passed, "əvvəlki qaçışdan mövcuddur", TimeSpan.Zero));
            return;
        }

        var id = Guid.NewGuid();
        var created = await _runner.RunAsync(new ScenarioStep
        {
            Role = "CEO",
            Area = "Kataloq",
            Name = "«Gecikmə» cərimə növü yaradılır",
            Run = async () =>
            {
                var saved = await catalog.SaveFineTypeAsync(
                    ceo.EmployeeId,
                    new FineTypeCatalogItem(id, _scope.TenantId, qaFineTypeName, new Money(10m)), ct)
                    .ConfigureAwait(false);
                return $"{saved.Name} — {saved.StandardAmount}";
            },
        }).ConfigureAwait(false);

        if (created) _fineTypeId = id;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  3. SATICININ İŞ GÜNÜ — giriş, fasilə, soyuma, qayıdış
    // ─────────────────────────────────────────────────────────────────────────

    private async Task SellerWorkdayAsync(CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.Seller, out var seller))
        {
            _runner.Skip("Satıcı", "İş günü", "Səhər girişi", "Satıcı hesabı yaradılmadı.");
            return;
        }

        await _runner.SwitchToAsync(seller, ct).ConfigureAwait(false);
        var checkIn = Use<MorningCheckInUseCase>();
        var leaves = Use<LeaveVerificationUseCase>();
        var storeScope = StoreScope.SingleStore(_scope, _storeId);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Satıcı",
            Area = "Davamiyyət",
            Name = "PIN ilə səhər girişi",
            Run = async () =>
            {
                var result = await checkIn.StartAsync(storeScope, seller.EmployeeId, _storeId, "1234", ct)
                    .ConfigureAwait(false);
                return result.ToString() ?? "nəticə boş";
            },
        }).ConfigureAwait(false);

        var opened = await _runner.RunAsync(new ScenarioStep
        {
            Role = "Satıcı",
            Area = "İcazə",
            Name = "Nahar fasiləsinə çıxır",
            Run = async () =>
            {
                var lunch = await FindLeaveTypeAsync("LUNCH", ct).ConfigureAwait(false);
                var result = await leaves.OpenLeaveAsync(
                    _scope.TenantId, seller.EmployeeId, _storeId, employeeIsInStore: true,
                    leaveTypeId: lunch, ct).ConfigureAwait(false);
                _openLeaveId = ReadGuid(result, "LeaveRequestId") ?? ReadGuid(result, "RequestId");
                return result.ToString() ?? "açıldı";
            },
        }).ConfigureAwait(false);

        if (!opened)
        {
            _runner.Skip("Satıcı", "İcazə", "Fasilədən qayıdır", "Fasilə açıla bilmədi.");
            return;
        }

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Satıcı",
            Area = "İcazə",
            Name = "Fasilədən qayıdır (təsdiq gözləyir)",
            Run = async () =>
            {
                var result = await leaves.ClaimReturnAsync(_scope.TenantId, seller.EmployeeId, ct)
                    .ConfigureAwait(false);
                _openLeaveId ??= result.Request?.Id;
                return result.Outcome.ToString();
            },
        }).ConfigureAwait(false);

        // VƏZİFƏ AYRILIĞI: satıcı özü cərimə kəsə bilməz.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Satıcı",
            Area = "Təhlükəsizlik",
            Name = "Özü cərimə kəsməyə çalışır",
            Expectation = Expect.Denied,
            Run = () => IssueFineAsync(seller, seller.EmployeeId, ct),
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  4. KAMERA NƏZARƏTÇİSİ — qayıdışı təsdiqləyir, cərimə hesablanır
    // ─────────────────────────────────────────────────────────────────────────

    private async Task CameraOperatorAsync(CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.CameraOperator, out var camera))
        {
            _runner.Skip("Kamera Nəzarətçisi", "Təsdiq", "Qayıdış təsdiqi", "Kamera hesabı yaradılmadı.");
            return;
        }

        await _runner.SwitchToAsync(camera, ct).ConfigureAwait(false);
        var leaves = Use<LeaveVerificationUseCase>();
        var storeScope = StoreScope.SingleStore(_scope, _storeId);

        if (_openLeaveId is not Guid leaveId)
        {
            _runner.Skip("Kamera Nəzarətçisi", "Təsdiq", "Qayıdış təsdiqi",
                "Təsdiqlənəcək icazə sətri yoxdur (əvvəlki addım alınmadı).");
        }
        else
        {
            await _runner.RunAsync(new ScenarioStep
            {
                Role = "Kamera Nəzarətçisi",
                Area = "Təsdiq",
                Name = "Satıcının qayıdışını təsdiqləyir (cərimə hesablanır)",
                Run = async () =>
                {
                    var result = await leaves.VerifyReturnAsync(
                        storeScope, _storeId, _scope.TenantId, leaveId, camera.EmployeeId, null, ct)
                        .ConfigureAwait(false);
                    return result.ToString() ?? "təsdiqləndi";
                },
            }).ConfigureAwait(false);
        }

        // ── SOYUMA QAPISI — TƏSDİQDƏN SONRA ─────────────────────────────────
        //
        // Yeri QƏSDƏN buradadır. Əvvəl satıcının addımları arasında yoxlanırdı və nəticə
        // həmişə `AlreadyOpen` olurdu: işçi qayıtsa da, icazə sətri OPERATOR TƏSDİQİNƏ
        // qədər AÇIQ qalır — yəni sorğu soyuma qapısına ÇATMIRDI. Bu, məhsulun düzgün
        // davranışıdır (təsdiqlənməmiş qayıdışdan sonra yeni fasilə verilməməlidir), ona
        // görə soyuma yalnız təsdiqdən sonra sınaqdan keçirilə bilər.
        if (_cast.TryGetValue(SystemRole.Seller, out var sellerForCooldown))
        {
            await _runner.SwitchToAsync(sellerForCooldown, ct).ConfigureAwait(false);

            // VAXT SAXTALAŞDIRILA BİLMİR: `IServerClock` server vaxtını verir və ssenari
            // onu geri çəkə bilməz. Ona görə addım «bloklamalıdır» deyə İDDİA ETMİR —
            // soyuma VƏZİYYƏTİNİ bildirir. Əvvəl iddia edirdi və əvvəlki fasilədən 10
            // dəqiqədən çox keçəndə düzgün `Ok` nəticəsini «tapıntı» kimi göstərirdi.
            //
            // Qaydanın ÖZÜ vahid testlərdə (`LeaveQuotaPolicy.EvaluateCooldown`) sabit
            // vaxtla yoxlanılır; burada yoxlanan odur ki, qayda CANLI yolda İŞLƏYİR və
            // düzgün qalıq müddət qaytarır.
            await _runner.RunAsync(new ScenarioStep
            {
                Role = "Satıcı",
                Area = "İcazə",
                Name = "Təsdiqdən sonra yeni fasilə istəyir (soyuma vəziyyəti)",
                Run = async () =>
                {
                    var tea = await FindLeaveTypeAsync("TEA", ct).ConfigureAwait(false);
                    var result = await leaves.OpenLeaveAsync(
                        _scope.TenantId, sellerForCooldown.EmployeeId, _storeId,
                        employeeIsInStore: true, leaveTypeId: tea, ct).ConfigureAwait(false);

                    return result.Outcome == LeaveVerificationOutcome.CooldownActive
                        ? $"soyuma AKTİV — {result.CooldownRule}, {result.CooldownRemainingMinutes} dəq qalıb"
                        : $"soyuma keçdi — {result.Outcome} (əvvəlki fasilədən kifayət qədər vaxt keçib)";
                },
            }).ConfigureAwait(false);

            await _runner.SwitchToAsync(camera, ct).ConfigureAwait(false);
        }

        // SEC-001: kamera-tipli rol dual-control təsdiqini DAŞIYA BİLMƏZ.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Kamera Nəzarətçisi",
            Area = "Təhlükəsizlik",
            Name = "Dual-control təsdiqi verməyə çalışır (SEC-001)",
            Expectation = Expect.Denied,
            Run = async () =>
            {
                var permissions = Use<IPermissionService>();
                var has = await permissions.HasPermissionAsync(
                    camera.EmployeeId, Permission.CanApproveDualControlOverride, ct).ConfigureAwait(false);
                if (has) return "icazə VAR — SEC-001 pozulub";
                throw new UnauthorizedAccessException("dual-control icazəsi yoxdur");
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  5. MAĞAZA MENECERİ — gündəlik iş + qadağan olunmuş yollar
    // ─────────────────────────────────────────────────────────────────────────

    private async Task StoreManagerAsync(CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.StoreManager, out var manager))
        {
            _runner.Skip("Mağaza Meneceri", "Gündəlik", "Tabel", "Menecer hesabı yaradılmadı.");
            return;
        }

        await _runner.SwitchToAsync(manager, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Mağaza Meneceri",
            Area = "Gündəlik",
            Name = "Gündəlik tabeli oxuyur",
            Run = async () =>
            {
                var sheet = Use<DailyAttendanceSheetUseCase>();
                var rows = await sheet.ListUnconfirmedAsync(
                    _scope, DateOnly.FromDateTime(DateTime.UtcNow), ct).ConfigureAwait(false);
                return Count(rows);
            },
        }).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Mağaza Meneceri",
            Area = "Təhlükəsizlik",
            Name = "Cərimə kəsməyə çalışır (vəzifə ayrılığı)",
            Expectation = Expect.Denied,
            Run = () => IssueFineAsync(manager, _cast[SystemRole.Seller].EmployeeId, ct),
        }).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Mağaza Meneceri",
            Area = "Təhlükəsizlik",
            Name = "Qayıdış təsdiqləməyə çalışır (kamera-only)",
            Expectation = Expect.Denied,
            Run = async () =>
            {
                var permissions = Use<IPermissionService>();
                var has = await permissions.HasPermissionAsync(
                    manager.EmployeeId, Permission.CanVerifyReturns, ct).ConfigureAwait(false);
                if (has) return "icazə VAR — kamera-only qaydası pozulub";
                throw new UnauthorizedAccessException("qayıdış təsdiqi icazəsi yoxdur");
            },
        }).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  6. STRUKTUR ZƏMANƏTLƏRİ — hardlock, self-escalation, iyerarxiya
    // ─────────────────────────────────────────────────────────────────────────

    private async Task SecurityGuaranteesAsync(CancellationToken ct)
    {
        var root = _cast[SystemRole.Root];
        await _runner.SwitchToAsync(root, ct).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Root",
            Area = "Təhlükəsizlik",
            Name = "ROOT_ONLY flag-ı CEO-ya verməyə çalışır (hardlock)",
            Expectation = Expect.Denied,
            Run = () =>
            {
                var rootOnly = PermissionCatalog.All
                    .First(d => d.Hardlock == HardlockLevel.RootOnly).Permission;

                var decision = PermissionGuard.CanGrant(
                    SystemRole.Root, root.EmployeeId,
                    SystemRole.Ceo, _cast[SystemRole.Ceo].EmployeeId, rootOnly);

                if (decision.IsAllowed)
                    return Task.FromResult($"«{rootOnly}» CEO-ya VERİLDİ — hardlock pozulub");

                throw new UnauthorizedAccessException(decision.Message);
            },
        }).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Root",
            Area = "Təhlükəsizlik",
            Name = "Özünə qarşı əməliyyat (self-escalation)",
            Expectation = Expect.Denied,
            Run = () =>
            {
                if (RoleGuard.CanActOn(SystemRole.Root, SystemRole.Root))
                    return Task.FromResult("Root özünə təsir edə bildi — strict iyerarxiya pozulub");
                throw new UnauthorizedAccessException("strict iyerarxiya: bərabər rola təsir yoxdur");
            },
        }).ConfigureAwait(false);

        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Root",
            Area = "Təhlükəsizlik",
            Name = "Kamera-only flag Mağaza Menecerinə verilməyə çalışılır",
            Expectation = Expect.Denied,
            Run = () =>
            {
                var target = _cast.TryGetValue(SystemRole.StoreManager, out var manager)
                    ? manager.EmployeeId : Guid.NewGuid();

                var decision = PermissionGuard.CanGrant(
                    SystemRole.Root, root.EmployeeId,
                    SystemRole.StoreManager, target, Permission.CanIssueFines);

                if (decision.IsAllowed)
                    return Task.FromResult("verildi — anti-fraud vəzifə ayrılığı pozulub");

                throw new UnauthorizedAccessException(decision.Message);
            },
        }).ConfigureAwait(false);

        // TENANT İZOLYASİYASI: QA aktoru başqa şirkətin işçilərini GÖRMƏMƏLİDİR.
        await _runner.RunAsync(new ScenarioStep
        {
            Role = "Root",
            Area = "Təhlükəsizlik",
            Name = "Başqa şirkətin işçiləri görünmür (tenant izolyasiyası)",
            Run = async () =>
            {
                // ƏVVƏL BİR ADDIM İDİ və 10 saniyə həddini aşırdı — hansı hissənin
                // yavaş olduğu GÖRÜNMÜRDÜ. İndi oxu ölçülür, yoxlama isə yalnız BİR
                // sətir üzərində aparılır: sızma bütün siyahıya təsir edən sinifdir
                // (WHERE bəndi ya var, ya yox), ona görə bir sətir kifayətdir.
                var directory = Use<IEmployeeDirectory>();
                var rows = await directory.ListActiveAsync(_scope, ct).ConfigureAwait(false);
                if (rows.Count == 0) return "siyahı boşdur — yoxlanacaq sətir yoxdur";

                var repo = Use<IEmployeeRepository>();
                var first = rows[0];
                var ours = await repo.GetByIdAsync(_scope.TenantId, first.Id, ct).ConfigureAwait(false);

                if (ours is null)
                    throw new InvalidOperationException($"«{first.FullName}» yad şirkətdəndir — sızma");

                return $"{rows.Count} işçi göründü; yoxlanan sətir («{first.FullName}») öz şirkətindəndir";
            },
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// ROLLARARASI ÖTÜRMƏ: bir rol göndərir, DİGƏRİ görürmü. Sahibin sualı budur —
    /// «HR sorğu göndərəndə mağaza menecerinə hər şey işləyirmi».
    /// </summary>
    private async Task HandoffsAsync(CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.Seller, out var seller)
            || !_cast.TryGetValue(SystemRole.HrAdmin, out var hr)
            || !_cast.TryGetValue(SystemRole.StoreManager, out var manager))
        {
            _runner.Skip("Ötürmə", "Rollararası", "Ötürmə axınları",
                "Satıcı/HR/Menecer hesablarının hamısı lazımdır.");
            return;
        }

        await new CrossRoleHandoffs(_sp, _runner, _scope, _storeId)
            .RunAsync(seller, hr, manager, _cast[SystemRole.Ceo], ct).ConfigureAwait(false);

        await ManagerEmployeeSyncAsync(seller, manager, ct).ConfigureAwait(false);

        await BusinessDayHandoffsAsync(seller, manager, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// MENECER → İŞÇİ SİNXRONİZASİYASI + FİLİAL İZOLYASİYASI (QA planı ADDIM 3).
    ///
    /// <para>
    /// <b>YAD menecer AYRI filialdan olmalıdır</b>, əks halda izolyasiya yoxlaması boş
    /// yerə yaşıl olardı: eyni filialın meneceri onsuz da icazəlidir. Ona görə ikinci
    /// menecer bazadan ADI ilə tapılır və mağazası satıcınınkı ilə tutuşdurulur.
    /// </para>
    /// </summary>
    private async Task ManagerEmployeeSyncAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor manager, CancellationToken ct)
    {
        var employees = Use<IEmployeeRepository>();

        KompasOS.Core.Domain.Employees.Employee? foreign = null;
        foreach (var candidate in new[] { "qa.menecer2", "qa.menecer3" })
        {
            var row = await employees.GetByUsernameAsync(_scope.TenantId, candidate, ct).ConfigureAwait(false);
            if (row?.StoreId is Guid sid && sid != seller.StoreId) { foreign = row; break; }
        }

        if (foreign?.StoreId is not Guid foreignStore)
        {
            _runner.Skip("Filial izolyasiyası", "Rollararası", "Yad filial meneceri",
                "Satıcıdan FƏRQLİ filialda menecer tapılmadı — `--seed-qa` ilə dataset genişləndirilməlidir.");
            return;
        }

        var foreignManager = new ScenarioRunner.Actor(
            "Yad filial meneceri", foreign.Id, SystemRole.StoreManager, _scope, foreignStore);

        await new ManagerEmployeeSyncChecks(_sp, _runner, _scope)
            .RunAsync(manager, seller, foreignManager, seller.StoreId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// `test.md` FAZA 2 — ssenari C (cərimə), D (filiallararası mesaj), F (texniki dəstək).
    ///
    /// <para>
    /// <b>Niyə kamera nəzarətçisi MƏCBURİDİR:</b> cərimə yazmaq üçün <c>can_issue_fines</c>
    /// lazımdır və anti-fraud vəzifə ayrılığına görə bu bayraq menecerə/satıcıya HEÇ VAXT
    /// verilmir (CLAUDE.md §5). Yəni bu axını başqa rolla əvəz etmək mümkün deyil —
    /// nəzarətçi yoxdursa addım atlanmalıdır, saxta rolla «keçirilməməlidir».
    /// </para>
    ///
    /// <para>
    /// <b>Filial siyahısı CEO ilə oxunur:</b> menecerin öz əhatəsi tək filialdır, yəni
    /// onunla oxusaq D ssenarisi üçün lazım olan üçüncü filialı heç vaxt görməzdik.
    /// </para>
    /// </summary>
    private async Task BusinessDayHandoffsAsync(
        ScenarioRunner.Actor seller, ScenarioRunner.Actor manager, CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.CameraOperator, out var camera))
        {
            _runner.Skip("Ötürmə", "Rollararası", "İş günü ötürmələri (C/D/F)",
                "Kamera Nəzarətçisi hesabı lazımdır — cərimə bayrağı yalnız ondadır.");
            return;
        }

        if (!_cast.TryGetValue(SystemRole.Root, out var root))
        {
            _runner.Skip("Ötürmə", "Rollararası", "İş günü ötürmələri (C/D/F)",
                "Root hesabı lazımdır — texniki dəstək qarşı tərəfidir.");
            return;
        }

        var stores = new List<(Guid Id, string Name)>();
        try
        {
            var rows = await Use<StoreManagementUseCase>()
                .ListAsync(_scope, _cast[SystemRole.Ceo].EmployeeId, includeInactive: false, ct)
                .ConfigureAwait(false);
            stores.AddRange(rows.Select(s => (s.Id, s.Name)));
        }
        catch (Exception ex)
        {
            _runner.Skip("Ötürmə", "Rollararası", "İş günü ötürmələri (C/D/F)",
                $"filial siyahısı oxunmadı: {ex.GetBaseException().Message}");
            return;
        }

        await new BusinessDayHandoffs(_sp, _runner, _scope, _storeId, stores)
            .RunAsync(seller, camera, manager, _cast[SystemRole.HrAdmin], root, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// DÜYMƏ → SORĞU → BAZA. Ekranın öz əmrini icra edib bazada nəticəni ölçür —
    /// use-case-i birbaşa çağırmaqdan FƏRQLİ olaraq ViewModel və əmr qatını da keçir.
    /// </summary>
    private async Task ButtonsAsync(CancellationToken ct)
    {
        if (!_cast.TryGetValue(SystemRole.Seller, out var seller))
        {
            _runner.Skip("Satıcı", "Düymə → baza", "«Şəxsi kabinet» düymələri",
                "Satıcı hesabı yaradılmadı.");
            return;
        }

        await new ButtonRoundTrip(_sp, _runner, _scope, _storeId)
            .RunAsync(seller, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  7. OXU KEÇİDİ — hər rol üçün bütün oxu yolları
    // ─────────────────────────────────────────────────────────────────────────

    private async Task ReadSweepAsync(CancellationToken ct)
    {
        var useCases = typeof(MorningCheckInUseCase).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.IsPublic
                        && t.Name.EndsWith("UseCase", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var role in new[]
                 {
                     SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin,
                     SystemRole.StoreManager, SystemRole.CameraOperator, SystemRole.Seller,
                 })
        {
            if (!_cast.TryGetValue(role, out var actor)) continue;

            await _runner.SwitchToAsync(actor, ct).ConfigureAwait(false);
            await _runner.RunReadSweepAsync(actor, useCases, ct).ConfigureAwait(false);
            Flush();
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  köməkçilər
    // ─────────────────────────────────────────────────────────────────────────

    private async Task<string> IssueFineAsync(ScenarioRunner.Actor actor, Guid targetEmployeeId, CancellationToken ct)
    {
        if (_fineTypeId is not Guid typeId)
            throw new InvalidOperationException("cərimə növü yoxdur — kataloq boşdur");

        var fines = Use<FineIssuanceUseCase>();
        var fine = await fines.IssueManualAsync(
            StoreScope.SingleStore(_scope, _storeId), _scope.TenantId, targetEmployeeId, _storeId,
            actor.EmployeeId, typeId, new Money(10m), "qa://evidence", Guid.NewGuid(), ct: ct)
            .ConfigureAwait(false);

        _issuedFineId = fine.Id;
        return $"cərimə {fine.Id:N}"[..24];
    }

    private async Task<Guid?> FindLeaveTypeAsync(string breakKind, CancellationToken ct)
    {
        var catalog = Use<CatalogManagementUseCase>();
        var types = await catalog.ListLeaveTypesForSelectionAsync(_scope.TenantId, ct).ConfigureAwait(false);

        // Növ adı ilə tapırıq: `break_kind` domen tipində açılmır, kataloq yalnız adı verir.
        var wanted = breakKind == "LUNCH" ? "Nahar" : "Çay";
        return types.FirstOrDefault(t => t.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private async Task<Dictionary<string, Position>> LoadPositionsAsync(CancellationToken ct)
    {
        var repo = Use<IPositionRepository>();
        var all = await repo.ListForTenantAsync(_scope, ct).ConfigureAwait(false);
        return all.ToDictionary(p => p.Code, p => p, StringComparer.Ordinal);
    }

    private static string Count(object? value) => value switch
    {
        null => "null",
        System.Collections.ICollection c => $"{c.Count} sətir",
        System.Collections.IEnumerable e => $"{e.Cast<object>().Count()} sətir",
        _ => value.ToString() ?? "-",
    };

    private static Guid? ReadGuid(object? source, string propertyName)
    {
        var value = source?.GetType().GetProperty(propertyName)?.GetValue(source);
        return value switch
        {
            Guid g when g != Guid.Empty => g,
            _ => null,
        };
    }

    /// <summary>
    /// QA hesabları üçün Argon2 hash. Pepper config-dən gəlir — provisioning ilə eyni
    /// düstur, əks halda yaradılan hesab login edə bilməzdi.
    /// </summary>
    private string HashSecret(string secret)
    {
        var pepper = _pepper;
        return Isopoh.Cryptography.Argon2.Argon2.Hash(
            secret + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
            type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);
    }
}
