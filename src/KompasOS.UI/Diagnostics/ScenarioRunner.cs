using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// SSENARİ MÜHƏRRİKİ — addımı icra edir, gözlənti ilə tutuşdurur, nəticəni yazır.
///
/// <para>
/// <b>Aktor həqiqidir.</b> Hər addımdan əvvəl <see cref="ICurrentActorContext"/> həmin
/// rolun REAL işçisinə keçirilir və icazələr BAZADAN oxunur. Belə olmasa yoxlama
/// mənasız olardı: rol defoltları bazadakı fərdi grant/revoke-dan daha geniş ola bilər,
/// yəni «işləyir» deyib istifadəçidə işləməyən nəticə alardıq.
/// </para>
/// </summary>
public sealed class ScenarioRunner
{
    private readonly IServiceProvider _sp;
    private readonly ICurrentActorContext _actor;
    private readonly IPermissionService? _permissions;
    private readonly ScenarioReport _report;

    /// <summary>
    /// Bir addımın icra həddi.
    ///
    /// <para>
    /// <b>30 saniyə çox idi (ölçüldü).</b> Oxu keçidi 7 rol × yüzlərlə metod çağırır;
    /// şəbəkəyə çıxan bir neçə metod (NTP, Telegram, lisenziya) həddə qədər gözləyirdi və
    /// bütün qaçış saatlarla uzanırdı. 10 saniyə real sorğu üçün bol, ilişən çağırışı isə
    /// tez kəsir — hesabatda onsuz da «cavab vermədi» kimi görünür.
    /// </para>
    /// </summary>
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    public ScenarioRunner(IServiceProvider sp, ScenarioReport report)
    {
        _sp = sp;
        _report = report;
        _actor = sp.GetRequiredService<ICurrentActorContext>();
        _permissions = sp.GetService<IPermissionService>();
    }

    /// <summary>Ssenari boyu «indi kim işləyir».</summary>
    public sealed record Actor(
        string Label,
        Guid EmployeeId,
        SystemRole Role,
        TenantScope Scope,
        Guid StoreId)
    {
        /// <summary>
        /// Bu rolun MAĞAZA əhatəsi.
        ///
        /// <para>
        /// <b>Nə sınmışdı:</b> hər rola <c>SingleStore</c> verilirdi və şəbəkə-səviyyəli
        /// oxular (icra xülasəsi, benchmark, şirkət hesabatları) <c>StoreScopeViolation</c>
        /// ilə dayanırdı. Bu, TAPINTI kimi görünürdü, halbuki səbəb ssenarinin özündə idi:
        /// CEO real həyatda bir mağazaya bağlı deyil.
        /// </para>
        ///
        /// <para>
        /// Mağazaya bağlı rollar (menecer, kamera, satıcı) TƏK mağaza görür — onların
        /// əhatəsi məhz belədir və geniş versə idik, əksinə, izolyasiya qüsurlarını
        /// gizlədərdik.
        /// </para>
        /// </summary>
        public StoreScope Stores => Role is SystemRole.StoreManager or SystemRole.CameraOperator or SystemRole.Seller
            ? StoreScope.SingleStore(Scope, StoreId)
            : StoreScope.AllStores(Scope);
    }

    /// <summary>
    /// Aktoru dəyişir və İCAZƏLƏRİ BAZADAN yükləyir.
    ///
    /// <para>
    /// <b>Niyə bazadan:</b> <c>ICurrentActorContext</c> effektiv icazə dəsti
    /// verilmədikdə rol defoltlarına düşür. Defolt dəst bazadakından GENİŞ ola bilər
    /// (fərdi revoke), ona görə onunla yoxlasaydıq ssenari «icazə var» deyib istifadəçidə
    /// rədd olunan əməliyyatı uğurlu sayardı — yəni ən vacib sinfi (icazə uyğunsuzluğu)
    /// görməzdi.
    /// </para>
    /// </summary>
    public async Task SwitchToAsync(Actor actor, CancellationToken ct = default)
    {
        _actor.SetAuthenticatedActor(
            actor.EmployeeId, actor.Role, actor.Scope, actor.Stores);

        if (_permissions is null) return;

        var effective = await _permissions
            .ListEffectiveAsync(actor.Scope, actor.EmployeeId, ct).ConfigureAwait(false);

        if (effective is not null) _actor.SetEffectivePermissions(effective);
    }

    /// <summary>Bir addımı icra edir və nəticəni hesabata yazır.</summary>
    public async Task<bool> RunAsync(ScenarioStep step)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(step.Timeout ?? StepTimeout);
            var detail = await step.Run().WaitAsync(cts.Token).ConfigureAwait(false);
            sw.Stop();

            // Keçdi — amma gözlənti RƏDD idisə, bu TAPINTIDIR.
            var outcome = step.Expectation == Expect.Succeeds ? StepOutcome.Passed : StepOutcome.Failed;
            var text = step.Expectation == Expect.Succeeds
                ? detail
                : $"RƏDD EDİLMƏLİ İDİ, amma baş tutdu → {detail}";

            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation, outcome, text, sw.Elapsed));
            return outcome == StepOutcome.Passed;
        }
        catch (Exception ex) when (IsPermissionDenial(ex))
        {
            sw.Stop();

            if (step.DenialIsExpectedOutcome)
            {
                // Oxu keçidi: bu rol bu yolu görmür — xəritənin bir xanası, qüsur deyil.
                _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                    StepOutcome.Denied, Short(ex.Message), sw.Elapsed));
                return true;
            }

            var ok = step.Expectation == Expect.Denied;
            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                ok ? StepOutcome.Passed : StepOutcome.Failed,
                ok ? "icazə ilə rədd edildi (düzgün)" : "İCAZƏ YOXDUR: " + Short(ex.Message), sw.Elapsed));
            return ok;
        }
        catch (Exception ex) when (IsNotConfigured(ex))
        {
            sw.Stop();
            // QURAŞDIRILMAMIŞ ≠ SINIQ. Bu iki hal eyni sətirdə görünsəydi hesabat
            // yanıldardı: son qaçışda 21 «tapıntı»nın HAMISI eyni boşluq idi —
            // vendor bazasının DSN-i verilməyib (7 rol × 3 metod). Oxuyan «21 şey
            // sınıb» başa düşürdü, halbuki bir operator addımı çatmırdı.
            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                StepOutcome.Skipped, "QURAŞDIRILMAYIB: " + Short(ex.Message), sw.Elapsed));
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            sw.Stop();
            // Biznes qaydası rəddi bu iki istisna ilə gəlir (domen `throw`-ları).
            var ok = step.Expectation == Expect.Rejected;
            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                ok ? StepOutcome.Passed : StepOutcome.Failed,
                ok ? "qayda ilə rədd edildi (düzgün): " + Short(ex.Message) : Short(ex.Message), sw.Elapsed));
            return ok;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            // İlişən çağırış AYRICA kateqoriyadır: «xəta verdi» ilə «cavab vermədi»
            // fərqli nasazlıqlardır və eyni sətirdə görünsəydi diaqnoz çətinləşərdi.
            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                StepOutcome.Failed,
                $"CAVAB VERMƏDİ — {(step.Timeout ?? StepTimeout).TotalSeconds:0} saniyə həddi aşıldı", sw.Elapsed));
            return false;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _report.Add(new StepResult(step.Role, step.Area, step.Name, step.Expectation,
                StepOutcome.Failed, ex.GetType().Name + ": " + Short(ex.Message), sw.Elapsed));
            return false;
        }
    }

    /// <summary>
    /// İSTİSNA İCAZƏ RƏDDİDİRMİ.
    ///
    /// <para>
    /// <b>Niyə tək tip kifayət etmir:</b> domen öz istisnalarını atır — məsələn
    /// <c>UnauthorizedFineIssuanceException</c> <c>Exception</c>-dan törəyir,
    /// <c>UnauthorizedAccessException</c>-dan YOX. Yalnız sonuncunu tutsaydıq ssenari
    /// işləyən təhlükəsizlik qapısını «sınıb» kimi göstərərdi — yanlış tapıntı.
    /// </para>
    ///
    /// <para>
    /// Ad üzrə tanıma seçildi, çünki ortaq baza sinfi yoxdur. Bu, ssenarinin daxili
    /// heuristikasıdır; məhsul kodunda belə yoxlama OLMAMALIDIR (orada konkret tip
    /// tutulur — bax <c>ManualFineIssueViewModel</c>).
    /// </para>
    /// </summary>
    private static bool IsPermissionDenial(Exception ex)
    {
        if (ex is UnauthorizedAccessException) return true;
        var name = ex.GetType().Name;
        return name.Contains("Unauthorized", StringComparison.Ordinal)
            || name.Contains("Forbidden", StringComparison.Ordinal)
            || name.Contains("PermissionDenied", StringComparison.Ordinal)
            // Mağaza əhatəsinin pozulması da SƏLAHİYYƏT sərhədidir: mağazaya bağlı rol
            // şirkət-səviyyəli oxunu apara bilməz. Bunu «xəta» saysaydıq hesabat düzgün
            // işləyən izolyasiya qapısını tapıntı kimi göstərərdi.
            || name.Contains("StoreScopeViolation", StringComparison.Ordinal);
    }

    /// <summary>
    /// İSTİSNA «QURAŞDIRILMAYIB» DEYİRMİ (sınıq deyil).
    ///
    /// <para>
    /// Ölçülmüş hal: vendor bazasının DSN-i verilmədikdə `MasterLicensePanel` və
    /// `VendorTelemetry` yolları hər rolda eyni mesajla dayanır. Bu, məhsulun
    /// <b>doğru</b> davranışıdır — səbəbi açıq deyir, sükutla boş nəticə qaytarmır —
    /// lakin «tapıntı» sütununda görünsəydi bir konfiqurasiya boşluğu 21 qüsur kimi
    /// oxunardı.
    /// </para>
    ///
    /// <para>
    /// Tanıma MESAJ üzrədir, çünki bu yollar adi <c>InvalidOperationException</c> atır
    /// və tipə görə biznes-qaydası rəddindən ayrılmır. Siyahı DARDIR: yalnız
    /// quraşdırma artefaktının adı çəkilən mesajlar. Genişləndirilsə həqiqi qüsur
    /// gizlənə bilər, ona görə hər yeni sətir ölçülmüş nümunə ilə əsaslandırılmalıdır.
    /// </para>
    /// </summary>
    private static bool IsNotConfigured(Exception ex)
    {
        if (ex is not (InvalidOperationException or ArgumentException)) return false;

        var message = ex.Message;
        return message.Contains("VENDOR_DB_DSN", StringComparison.Ordinal)
            || message.Contains("vendor.dsn", StringComparison.Ordinal);
    }

    /// <summary>Əvvəlki addım alınmadığı üçün icra edilməyən addım — susdurulmur, yazılır.</summary>
    public void Skip(string role, string area, string name, string why) =>
        _report.Add(new StepResult(role, area, name, Expect.Succeeds, StepOutcome.Skipped, why, TimeSpan.Zero));

    // ─────────────────────────────────────────────────────────────────────────
    //  OXU KEÇİDİ — hər use-case-in hər oxu metodunu bu rolun gözü ilə çağırır
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Metod adı OXUYAN əməliyyatı bildirirmi. Siyahı QISA və MÜHAFİZƏKARDIR: şübhəli ad
    /// (məs. <c>Evaluate</c>, <c>Apply</c>) kənarda qalır, çünki bu keçid REAL bazada
    /// işləyir və yanlışlıqla yazan bir metod ssenarini məlumat pozan alətə çevirərdi.
    /// </summary>
    private static readonly string[] ReadPrefixes =
    {
        "List", "Get", "Count", "Resolve", "Describe", "Find", "Query", "Fetch", "Read", "Summar",
    };

    /// <summary>Adında bunlardan biri keçirsə metod OXUMUR — icra edilmir.</summary>
    private static readonly string[] MutatingWords =
    {
        "Save", "Write", "Delete", "Remove", "Create", "Update", "Set", "Apply", "Approve",
        "Reject", "Issue", "Submit", "Start", "Stop", "Execute", "Send", "Publish", "Cancel",
        "Reset", "Switch", "Register", "Block", "Enroll", "Mark", "Sync", "Import", "Export",
        "Rotate", "Revoke", "Grant", "Purge", "Archive", "Close", "Open", "Assign", "Release",
    };

    /// <summary>
    /// Bu rolun gözü ilə bütün oxu yollarını çağırır.
    ///
    /// <para>
    /// <b>Niyə refleksiya:</b> 82 use-case-in yüzlərlə oxu metodu var. Onları əl ilə
    /// yazsaydıq ssenari həmişə yarımçıq qalardı və məhz yazılmayan yer sınardı. Burada
    /// ƏHATƏ mexanikidir: yeni use-case əlavə olunan kimi ssenariyə düşür.
    /// </para>
    /// </summary>
    public async Task RunReadSweepAsync(Actor actor, IReadOnlyList<Type> useCases, CancellationToken ct = default)
    {
        foreach (var type in useCases)
        {
            object? instance;
            try { instance = _sp.GetService(type); }
            catch (Exception ex)
            {
                _report.Add(new StepResult(actor.Label, "Servis qurulması", type.Name, Expect.Succeeds,
                    StepOutcome.Failed, "DI qura bilmədi: " + Short(ex.Message), TimeSpan.Zero));
                continue;
            }

            if (instance is null) continue;

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.IsSpecialName || method.GetBaseDefinition() != method) continue;
                if (!IsReadMethod(method.Name)) continue;
                if (!TryBuildArguments(method, actor, out var args)) continue;

                var label = type.Name.Replace("UseCase", string.Empty, StringComparison.Ordinal)
                            + " → " + method.Name.Replace("Async", string.Empty, StringComparison.Ordinal);

                await RunAsync(new ScenarioStep
                {
                    Role = actor.Label,
                    Area = "Oxu yolları",
                    Name = label,
                    Expectation = Expect.Succeeds,
                    DenialIsExpectedOutcome = true,
                    Run = () => InvokeAsync(instance, method, args),
                }).ConfigureAwait(false);
            }
        }
    }

    private static bool IsReadMethod(string name)
    {
        if (!ReadPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))) return false;
        // `GetOrCreate…`, `ResolveAndSave…` kimi hibrid adlar kənarda qalır.
        return !MutatingWords.Any(w => name.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// Parametrləri sintez edir. Bir parametri doldura bilmirsə metod ATLANIR — uydurma
    /// dəyər göndərmək «işləmir» nəticəsi verib yanlış tapıntı yaradardı.
    /// </summary>
    private static bool TryBuildArguments(MethodInfo method, Actor actor, out object?[] args)
    {
        var parameters = method.GetParameters();
        args = new object?[parameters.Length];

        var now = DateTimeOffset.UtcNow;
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            var name = p.Name ?? string.Empty;
            var isEnd = name.Contains("end", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("to", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("until", StringComparison.OrdinalIgnoreCase);

            if (t == typeof(CancellationToken)) { args[i] = CancellationToken.None; continue; }
            if (t == typeof(TenantScope)) { args[i] = actor.Scope; continue; }
            if (t == typeof(StoreScope)) { args[i] = actor.Stores; continue; }

            if (t == typeof(Guid))
            {
                args[i] = GuidFor(name, actor);
                if (args[i] is not null) continue;
                if (p.HasDefaultValue) { args[i] = p.DefaultValue; continue; }
                return false;
            }

            if (t == typeof(DateTimeOffset)) { args[i] = isEnd ? now.AddDays(1) : monthStart; continue; }
            if (t == typeof(DateTime)) { args[i] = (isEnd ? now.AddDays(1) : monthStart).UtcDateTime; continue; }
            if (t == typeof(DateOnly)) { args[i] = isEnd ? today.AddDays(1) : today.AddDays(-30); continue; }

            if (p.HasDefaultValue) { args[i] = p.DefaultValue; continue; }

            if (t == typeof(int) || t == typeof(short) || t == typeof(long))
            {
                args[i] = Convert.ChangeType(NumberFor(name), t, CultureInfo.InvariantCulture);
                continue;
            }

            if (t == typeof(bool)) { args[i] = false; continue; }

            // Qalan hər şey (string, domen tipləri, enum) üçün uydurma dəyər YOXDUR.
            return false;
        }

        return true;
    }

    private static object? GuidFor(string name, Actor actor)
    {
        if (name.Contains("tenant", StringComparison.OrdinalIgnoreCase)) return actor.Scope.TenantId;
        if (name.Contains("store", StringComparison.OrdinalIgnoreCase)) return actor.StoreId;
        if (name.Contains("actor", StringComparison.OrdinalIgnoreCase)
            || name.Contains("employee", StringComparison.OrdinalIgnoreCase)
            || name.Contains("user", StringComparison.OrdinalIgnoreCase)
            || name.Contains("requested", StringComparison.OrdinalIgnoreCase)
            || name.Contains("viewer", StringComparison.OrdinalIgnoreCase)) return actor.EmployeeId;
        return null;
    }

    /// <summary>
    /// Rəqəm parametrinin dəyəri — ADINDAN çıxarılır.
    ///
    /// <para>
    /// <b>`year`/`month` təqvimdən gəlir.</b> Əvvəl hamısına 1 verilirdi və hesabat
    /// «İl yararsızdır: 1» kimi sətirlərlə dolurdu — bunlar məhsulun qüsuru DEYİL,
    /// ssenarinin uydurduğu dəyərin nəticəsidir. Yanlış tapıntı siyahıya olan etibarı
    /// öldürür, ona görə sintez real dəyərlərə yaxın olmalıdır.
    /// </para>
    /// </summary>
    private static int NumberFor(string name)
    {
        var now = DateTimeOffset.UtcNow;

        if (name.Equals("year", StringComparison.OrdinalIgnoreCase)) return now.Year;
        if (name.Equals("month", StringComparison.OrdinalIgnoreCase)) return now.Month;

        if (name.Contains("page", StringComparison.OrdinalIgnoreCase)
            || name.Contains("limit", StringComparison.OrdinalIgnoreCase)
            || name.Contains("take", StringComparison.OrdinalIgnoreCase)
            || name.Contains("max", StringComparison.OrdinalIgnoreCase)) return 25;
        if (name.Contains("day", StringComparison.OrdinalIgnoreCase)) return 30;
        if (name.Contains("month", StringComparison.OrdinalIgnoreCase)) return 3;
        if (name.Contains("hour", StringComparison.OrdinalIgnoreCase)) return 24;
        return 1;
    }

    /// <summary>Metodu çağırır və nəticəni insan oxuyan mətnə çevirir.</summary>
    private static async Task<string> InvokeAsync(object instance, MethodInfo method, object?[] args)
    {
        object? raw;
        try
        {
            raw = method.Invoke(instance, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // Refleksiya istisnanı bükür — ssenari ƏSL səbəbi görməlidir.
            throw ex.InnerException;
        }

        if (raw is Task task)
        {
            await task.ConfigureAwait(false);
            if (method.ReturnType.IsGenericType)
                raw = method.ReturnType.GetProperty("Result")?.GetValue(task);
            else
                return "icra olundu";
        }
        else if (raw is ValueTask valueTask)
        {
            await valueTask.ConfigureAwait(false);
            return "icra olundu";
        }

        return Describe(raw);
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        string s => s.Length > 60 ? s[..60] + "…" : s,
        ICollection collection => $"{collection.Count} sətir",
        IEnumerable enumerable => $"{enumerable.Cast<object>().Count()} sətir",
        _ => Short(value.ToString() ?? value.GetType().Name),
    };

    private static string Short(string text)
    {
        var line = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length > 160 ? line[..160] + "…" : line;
    }
}
