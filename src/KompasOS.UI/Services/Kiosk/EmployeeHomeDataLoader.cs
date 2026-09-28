using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KompasOS.Core.Application.Announcements;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.ViewModels.Kiosk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services.Kiosk;

/// <summary>Kiosk sessiyasının HƏQİQİ kimlik konteksti — PIN doğrulamasından gəlir.</summary>
/// <param name="Scope">PIN-i doğrulayan tenant. Uydurma scope QURULMUR.</param>
/// <param name="EmployeeId">Doğrulanmış işçi.</param>
/// <param name="StoreId">Terminalın mağazası. <c>null</c> ola bilər (tək-mağazalı quraşdırmada
/// PIN axtarışı bütün mağazalara baxır) — mağazaya bağlı kartlar bunu SƏBƏB kimi göstərir,
/// təsadüfi bir mağaza SEÇMİR.</param>
/// <param name="EarnsSalesPoints">
/// İşçinin satış xalı varmı (<see cref="KompasOS.Core.Domain.SalesPoints.SalesPointsEligibility"/>).
/// <c>false</c> olduqda «Xallar» kartı ÜMUMİYYƏTLƏ göstərilmir və xal sorğusu atılmır.
/// Defolt <c>false</c>-dur (fail-closed): konteksti quran yeni ekran bayrağı unutsa kart
/// gizli qalır — «görmək = səlahiyyət» qaydası ilə eyni istiqamət.
/// </param>
public sealed record KioskHomeContext(
    TenantScope Scope, Guid EmployeeId, Guid? StoreId, bool EarnsSalesPoints = false);

/// <summary>
/// Kiosk «İşçi ana ekranı» 8 kartını REAL məlumatla doldurur.
/// <para>
/// <b>Prinsip: uydurma rəqəm YOXDUR.</b> Mənbəsi olmayan və ya yüklənməyən kart boş qalır və
/// yanında Azərbaycanca səbəb göstərilir. Sükutla 0 göstərmək (<c>catch {}</c>) bu ekranda
/// QADAĞANDIR — «cəriməniz yoxdur» yalanı ən ağır nəticəni verir.
/// </para>
/// <para>
/// <b>Kartlar müstəqildir:</b> hər biri öz <c>try/catch</c>-i ilə yüklənir və
/// <see cref="Task.WhenAll(IEnumerable{Task})"/> ilə paralel gedir — birinin xətası
/// digər yeddisini boş qoymur.
/// </para>
/// <para>
/// <b>UI thread:</b> repozitoriya çağırışları <c>ConfigureAwait(false)</c> ilə fon thread-də
/// başa çatır; VM-ə (o cümlədən <c>ObservableCollection</c>-lara) toxunuş HƏMİŞƏ
/// <see cref="ApplyOnUiAsync"/> vasitəsilə dispatcher üzərindən edilir. Python versiyasındakı
/// çökmələrin bir hissəsi məhz fon thread-dən UI kolleksiyasına yazmaqdan gəlirdi
/// (CLAUDE.md — konkurrensiya həssas sahə).
/// </para>
/// </summary>
public sealed class EmployeeHomeDataLoader
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<EmployeeHomeDataLoader> _log;

    public EmployeeHomeDataLoader(IServiceProvider sp, ILogger<EmployeeHomeDataLoader> log)
    {
        _sp = sp;
        _log = log;
    }

    /// <summary>Bütün 8 kartı (+ elan kartının «Yaxınlaşan günlər» bölməsini) paralel yükləyir.
    /// Bu metod İSTİSNA ATMIR — hər kartın xətası öz kartında mətn kimi görünür, çünki bir
    /// kartın çökməsi kiosk sessiyasını dayandırmamalıdır.</summary>
    public async Task LoadAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(ctx);

        await Task.WhenAll(
            LoadFinesAsync(vm, ctx, ct),
            LoadAnnualLeaveAsync(vm, ctx, ct),
            LoadTransferAsync(vm, ctx, ct),
            LoadOpenShiftsAsync(vm, ctx, ct),
            LoadAnnouncementsAsync(vm, ctx, ct),
            LoadTasksAsync(vm, ctx, ct),
            LoadPointsAsync(vm, ctx, ct),
            LoadHandoffNotesAsync(vm, ctx, ct),
            LoadUpcomingDaysAsync(vm, ctx, ct)).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 3) CƏRİMƏLƏR — bu ekranın ƏN HƏSSAS kartı.
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>IFineRepository.ListVisibleForEmployeeAsync</c> — PENDING_REVIEW sətirləri portun
    /// özündə süzülür (bax <c>Fine.cs</c> «İKİ MƏRHƏLƏLİ GÖRÜNMƏ»).
    /// <para>
    /// <b>Mağaza süzgəci ötürülmür (<c>storeId: null</c>):</b> cərimə işçinin maaşından
    /// kəsilir, mağazanın yox — filial dəyişən işçi köhnə cəriməsinə etiraz hüququnu
    /// itirməməlidir. Terminalın mağazası burada süzgəc DEYİL.
    /// </para>
    /// </summary>
    private async Task LoadFinesAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var repo = Required<IFineRepository>("Cərimə");
            var (now, trust) = await NowAsync(ct).ConfigureAwait(false);
            var fines = await repo
                .ListVisibleForEmployeeAsync(ctx.Scope, ctx.EmployeeId, storeId: null, ct)
                .ConfigureAwait(false);

            await ApplyOnUiAsync(() =>
            {
                vm.FinesStatus = "";
                vm.ApplyFines(fines, now, trust == TimeTrustLevel.ServerVerified);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_FINES_LOAD_FAILED emp={Emp} tenant={Tenant}",
                ctx.EmployeeId, ctx.Scope.TenantId);
            await ApplyOnUiAsync(() =>
            {
                // «0 ₼» YAZILMIR — sıfır «cəriməniz yoxdur» kimi oxunur. «—» bilinməyəndir.
                vm.FinesCount = 0;
                vm.FinesTotalText = "—";
                vm.LatestFineNote = null;
                vm.AppealDaysLeft = 0;
                vm.HasAppealCountdown = false;
                vm.FinesStatus = "Cərimə məlumatı yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 4) İLLİK MƏZUNİYYƏT BALANSI
    // ─────────────────────────────────────────────────────────────────────────

    private async Task LoadAnnualLeaveAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var repo = Required<IAnnualLeaveRepository>("İllik məzuniyyət");
            var (now, _) = await NowAsync(ct).ConfigureAwait(false);
            // Balans sətri İL üzrədir; cari il server vaxtından götürülür (lokal saat yox).
            var balance = await repo
                .GetBalanceAsync(ctx.Scope.TenantId, ctx.EmployeeId, now.Year, ct)
                .ConfigureAwait(false);

            await ApplyOnUiAsync(() => vm.ApplyAnnualLeave(balance)).ConfigureAwait(false);

            // Gözləyən sorğu — bu gündən bir il irəliyə kəsişən İLK gözləyən sorğu. Ayrı «işçinin
            // sorğuları» portu yazılmadı: dublikat qoruyucusunun istifadə etdiyi eyni sorğu kifayətdir,
            // kart isə yalnız «gözləyən var/yoxdur» sualına cavab verir. Oxu uğursuz olsa balans
            // qalır — kartın əsas rəqəmi bu əlavə sətrə görə itməməlidir.
            try
            {
                var today = DateOnly.FromDateTime(now.UtcDateTime);
                var pending = await repo
                    .FindOverlappingPendingAsync(ctx.Scope.TenantId, ctx.EmployeeId, today, today.AddYears(1), ct)
                    .ConfigureAwait(false);
                await ApplyOnUiAsync(() => vm.ApplyAnnualLeavePending(pending)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "KIOSK_ANNUAL_LEAVE_PENDING_FAILED");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_LEAVE_LOAD_FAILED emp={Emp}", ctx.EmployeeId);
            await ApplyOnUiAsync(() =>
            {
                vm.AnnualLeaveDaysTotal = 0;
                vm.AnnualLeaveDaysUsed = 0;
                vm.AnnualLeaveDaysAvailable = 0;
                vm.AnnualLeaveStatus = "Məzuniyyət balansı yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 5) FİLİAL KÖÇÜRMƏ SORĞUSU
    // ─────────────────────────────────────────────────────────────────────────

    private async Task LoadTransferAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var repo = Required<IEmployeeTransferRepository>("Filial köçürmə");
            var open = await repo
                .FindOpenForEmployeeAsync(ctx.Scope.TenantId, ctx.EmployeeId, ct)
                .ConfigureAwait(false);

            await ApplyOnUiAsync(() =>
            {
                vm.TransferStatus = "";
                // Açıq sorğu yoxdursa `null` — kartda «sorğu yoxdur» mətni deyil, BOŞLUQ
                // olur (mövcud XAML davranışı), çünki bu, xəta deyil, normal haldır.
                vm.TransferRequestStatus = open is null
                    ? null
                    : DescribeTransfer(open);
                // K-17: geri götürmə əmri konkret sorğuya bağlanmalıdır. Yalnız HƏLƏ
                // QƏRAR VERİLMƏMİŞ sorğu geri götürülə bilər — təsdiqlənmiş və ya rədd
                // edilmiş sorğudan «əl çəkmək» mənasızdır.
                vm.TransferRequestId = open is not null && open.Status == TransferStatus.PendingApproval
                    ? open.Id
                    : null;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_TRANSFER_LOAD_FAILED emp={Emp}", ctx.EmployeeId);
            await ApplyOnUiAsync(() =>
            {
                vm.TransferRequestStatus = null;
                vm.TransferRequestId = null;
                vm.TransferStatus = "Köçürmə sorğusu yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    private static string DescribeTransfer(EmployeeTransferRequest r) => r.Status switch
    {
        TransferStatus.PendingApproval => "Baxılır",
        TransferStatus.Approved => "Təsdiqləndi",
        TransferStatus.Rejected => "Rədd edildi",
        _ => r.Status.ToString(),
    };

    // ─────────────────────────────────────────────────────────────────────────
    // 7) AÇIQ NÖVBƏLƏR
    // ─────────────────────────────────────────────────────────────────────────

    private async Task LoadOpenShiftsAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            if (ctx.StoreId is not Guid storeId)
            {
                // Mağaza bilinmirsə bütün tenant-in açıq növbələrini göstərmək YANLIŞ olardı:
                // işçi başqa şəhərdəki filialın növbəsini «öz» növbəsi kimi görərdi.
                await ApplyOnUiAsync(() =>
                {
                    vm.OpenShifts.Clear();
                    vm.OpenShiftsStatus = "Terminal mağazaya bağlanmayıb — açıq növbələr göstərilmir.";
                }).ConfigureAwait(false);
                return;
            }

            var repo = Required<IOpenShiftRepository>("Açıq növbə");
            var (now, _) = await NowAsync(ct).ConfigureAwait(false);
            var postings = await repo
                .ListOpenAsync(ctx.Scope.TenantId, new[] { storeId }, DateOnly.FromDateTime(now.UtcDateTime), ct)
                .ConfigureAwait(false);

            var rows = postings
                .Where(p => p.Status == OpenShiftStatus.Open)
                .OrderBy(p => p.Slot.ShiftDate)
                .Take(5)
                .Select(ToOpenShiftRow)
                .ToList();

            await ApplyOnUiAsync(() =>
            {
                vm.OpenShifts.Clear();
                foreach (var r in rows) vm.OpenShifts.Add(r);
                vm.OpenShiftsStatus = rows.Count == 0 ? "Hazırda açıq növbə yoxdur." : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_OPENSHIFTS_LOAD_FAILED store={Store}", ctx.StoreId);
            await ApplyOnUiAsync(() =>
            {
                vm.OpenShifts.Clear();
                vm.OpenShiftsStatus = "Açıq növbələr yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <c>WorkModeId</c> → ad çevrilməsi üçün iş rejimi kataloqu portu YOXDUR
    /// (<c>kompasos.work_modes</c> üçün repository hələ yazılmayıb). Uydurma «Səhər ·
    /// 09:00–18:00» mətni QOYULMUR — göstərilə bilməyən dəyər açıq şəkildə belə deyilir.
    /// </summary>
    private static OpenShift ToOpenShiftRow(OpenShiftPosting p) => new(
        Id: p.Id,
        DateLabel: p.Slot.ShiftDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        WorkModeLabel: "İş rejimi adı mövcud deyil");

    // ─────────────────────────────────────────────────────────────────────────
    // 8) ELANLAR
    // ─────────────────────────────────────────────────────────────────────────

    private async Task LoadAnnouncementsAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var useCase = Required<AnnouncementUseCase>("Elan");
            var days = await VisibilityDaysAsync(ctx.Scope, ct).ConfigureAwait(false);
            var items = await useCase
                .ListVisibleAsync(ctx.Scope.TenantId, ctx.StoreId, days, ct)
                .ConfigureAwait(false);

            var rows = items
                .OrderByDescending(a => a.CreatedAt)
                .Take(5)
                .Select(a => new ViewModels.Kiosk.Announcement(
                    Title: a.TitleAz,
                    Message: a.Message,
                    ScopeText: a.Scope == AnnouncementScope.All
                        ? "Bütün mağazalar"
                        : $"{a.TargetStoreIds.Count} mağaza",
                    DateLabel: a.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)))
                .ToList();

            await ApplyOnUiAsync(() =>
            {
                vm.Announcements.Clear();
                foreach (var r in rows) vm.Announcements.Add(r);
                vm.AnnouncementsStatus = rows.Count == 0 ? "Aktiv elan yoxdur." : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_ANNOUNCEMENTS_LOAD_FAILED tenant={Tenant}", ctx.Scope.TenantId);
            await ApplyOnUiAsync(() =>
            {
                vm.Announcements.Clear();
                vm.AnnouncementsStatus = "Elanlar yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 8b) YAXINLAŞAN GÜNLƏR (ad günləri) — elanların ALTINDA, eyni kartda.
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>AnnouncementUseCase.ListUpcomingBirthdaysAsync</c> — bu gün + qarşıdakı günlər.
    /// <para>
    /// <b>Mağaza süzgəci ötürülmür:</b> ad günü ŞİRKƏT hadisəsidir — başqa filialdakı
    /// həmkarın ad gününü də görmək istifadəçinin açıq tələbidir («bütün işçilərin
    /// səhifəsinə düşməlidir»).
    /// </para>
    /// <para>
    /// <b>Yaş/doğum ili GÖSTƏRİLMİR</b> — port onu qaytarmır və sətir yalnız ad + gün-ay
    /// daşıyır. Bu kartın xətası digər kartları boş qoymur (öz try/catch-i var).
    /// </para>
    /// </summary>
    private async Task LoadUpcomingDaysAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var useCase = Required<AnnouncementUseCase>("Yaxınlaşan günlər");
            var days = await useCase.ListUpcomingBirthdaysAsync(ctx.Scope, ct).ConfigureAwait(false);

            var rows = days
                .Take(MaxCardRows)
                .Select(d => new ViewModels.Kiosk.UpcomingDay(
                    Name: d.FullName,
                    // İL YOXDUR: «dd MMMM» — qeyd gününün gün/ayı.
                    DateLabel: d.Occurrence.ToString("dd MMMM", AzCulture),
                    WhenLabel: WhenLabel(d.DaysUntil)))
                .ToList();

            await ApplyOnUiAsync(() =>
            {
                vm.UpcomingDays.Clear();
                foreach (var r in rows) vm.UpcomingDays.Add(r);
                vm.UpcomingDaysStatus = rows.Count == 0
                    ? "Yaxın günlərdə ad günü yoxdur."
                    : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_UPCOMING_DAYS_LOAD_FAILED tenant={Tenant}", ctx.Scope.TenantId);
            await ApplyOnUiAsync(() =>
            {
                vm.UpcomingDays.Clear();
                // «Ad günü yoxdur» YAZILMIR — bu, yüklənməmə halının yalanı olardı.
                vm.UpcomingDaysStatus = "Yaxınlaşan günlər yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>«Bu gün» / «Sabah» / «N gün sonra» — çılpaq tarix işçiyə heç nə demir.</summary>
    internal static string WhenLabel(int daysUntil) => daysUntil switch
    {
        <= 0 => "Bu gün",
        1 => "Sabah",
        _ => $"{daysUntil} gün sonra",
    };

    /// <summary>Ay adları üçün Azərbaycan mədəniyyəti — <c>EmployeeHomeViewModel</c> ilə eyni
    /// fallback zənciri (ICU olmayan mühitdə invariant).</summary>
    private static readonly CultureInfo AzCulture = ResolveAzCulture();

    private static CultureInfo ResolveAzCulture()
    {
        try { return CultureInfo.GetCultureInfo("az-Latn-AZ"); }
        catch (CultureNotFoundException) { }
        try { return CultureInfo.GetCultureInfo("az"); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    private Task<int> VisibilityDaysAsync(TenantScope scope, CancellationToken ct) =>
        LimitIntAsync(scope, SystemLimitKey.AnnouncementVisibilityDays, ct);

    /// <summary><c>system_limits</c> oxu — port qeydiyyatdan keçməyibsə <c>DefaultLimits</c>
    /// cədvəlinə düşür. Sabit ədəd BURADA YARADILMIR: hər limitin tək mənbəyi
    /// <see cref="DefaultLimits"/>-dir, ikinci nüsxə biri dəyişəndə sükutla köhnə qalardı.</summary>
    private async Task<int> LimitIntAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct)
    {
        var limits = _sp.GetService<ISystemLimits>();
        if (limits is null)
        {
            var fallback = DefaultLimits.Get(key);
            return int.TryParse(fallback, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }
        return await limits.GetIntAsync(scope, key, ct).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1) TAPŞIRIQLAR
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>ITaskRepository.ListOpenForAssigneeAsync</c> — YALNIZ işçinin ÖZ bağlanmamış
    /// tapşırıqları (süzgəc portun SQL-indədir).
    /// <para>
    /// <b>Mağaza süzgəci ötürülmür:</b> tapşırıq ŞƏXSƏ verilir — filial dəyişən işçi köhnə
    /// filialda aldığı tapşırığı görməkdə davam etməlidir.
    /// </para>
    /// </summary>
    private async Task LoadTasksAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            var repo = Required<ITaskRepository>("Tapşırıq");
            var (now, _) = await NowAsync(ct).ConfigureAwait(false);
            var tasks = await repo
                .ListOpenForAssigneeAsync(ctx.Scope, ctx.EmployeeId, ct)
                .ConfigureAwait(false);

            var rows = tasks.Take(MaxCardRows).Select(t => ToTaskRow(t, now)).ToList();

            await ApplyOnUiAsync(() =>
            {
                vm.Tasks.Clear();
                foreach (var r in rows) vm.Tasks.Add(r);
                vm.TasksStatus = rows.Count == 0 ? "Açıq tapşırığınız yoxdur." : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_TASKS_LOAD_FAILED emp={Emp}", ctx.EmployeeId);
            await ApplyOnUiAsync(() =>
            {
                vm.Tasks.Clear();
                vm.TasksStatus = "Tapşırıqlar yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// <paramref name="isDone"/> HƏMİŞƏ <c>false</c>-dur və bu QƏSDƏNDİR: port yalnız
    /// bağlanmamış tapşırıqları qaytarır, <c>EVIDENCE_SUBMITTED</c> isə «bitdi» DEYİL —
    /// təsdiq gözləyir və rədd edilə bilər. Onu «tamamlandı» kimi işarələmək işçini
    /// yenidən göndərmə ehtiyacından xəbərsiz qoyardı.
    /// </summary>
    internal static TaskRow ToTaskRow(TaskItem t, DateTimeOffset now) =>
        new(Id: t.Id, Title: t.Title, DueLabel: DeadlineLabel(t.Deadline, now), IsDone: false);

    /// <summary>Son tarixin insan oxuyan qısa forması. Vaxtı keçmiş tapşırıq AÇIQ deyilir —
    /// «02.08» tarixi işçiyə gecikmənin faktını çatdırmır.
    /// <para>
    /// Gün fərqi UTC TARİXLƏRİ üzərindən sayılır, saat fərqi üzərindən yox: 23 saat sonrakı
    /// son tarix «Sabah» ola bilər (gecə yarısını keçirsə) və ya «Bu gün» qala bilər —
    /// işçinin gözlədiyi cavab təqvim günüdür, 24 saatlıq blok deyil.
    /// </para></summary>
    internal static string DeadlineLabel(DateTimeOffset deadline, DateTimeOffset now)
    {
        if (deadline < now) return "Vaxtı keçib";
        var days = deadline.UtcDateTime.Date.Subtract(now.UtcDateTime.Date).Days;
        return days switch
        {
            0 => "Bu gün",
            1 => "Sabah",
            _ => deadline.ToLocalTime().ToString("dd.MM", CultureInfo.InvariantCulture),
        };
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 2) XALLAR
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>IPointsEntryRepository.GetCardSummaryAsync</c> — TƏK aqreqat sorğu
    /// (<c>points_ledger</c> cəmi + bloklanmış mükafat xalları + <c>rewards</c> kataloqu).
    /// <para>
    /// <b>Ay sərhədi SERVER vaxtından hesablanır</b> (<c>IServerClock</c>): balans KUMULYATİVDİR
    /// (xallar aydan-aya köçür — sahibin qaydası 2026-09-28), «bu ay» sətri isə təqvim ayı üzrə.
    /// Lokal saat İSTİFADƏ OLUNMUR — terminalın saatı sürüşsə, işçi başqa ayın rəqəmini görərdi.
    /// </para>
    /// </summary>
    private async Task LoadPointsAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        // Xal YALNIZ satış edənlərdədir (Satıcı, Mağaza meneceri). Digər rollar üçün kart
        // gizlənir və sorğu ATILMIR — «0 xal» göstərmək onlardan xal gözlənildiyini deyərdi.
        // Bayraq await-dən ƏVVƏL qoyulur ki, kart görünüb sonra yox olmasın.
        await ApplyOnUiAsync(() => vm.ShowPointsCard = ctx.EarnsSalesPoints).ConfigureAwait(false);
        if (!ctx.EarnsSalesPoints) return;

        try
        {
            var repo = Required<IPointsEntryRepository>("Xal");
            var (now, _) = await NowAsync(ct).ConfigureAwait(false);
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var summary = await repo
                .GetCardSummaryAsync(
                    ctx.Scope, ctx.EmployeeId,
                    periodStart: PointsPeriod.Containing(today).Start,
                    monthStart: new DateOnly(today.Year, today.Month, 1),
                    ct)
                .ConfigureAwait(false);

            await ApplyOnUiAsync(() =>
            {
                vm.PointsTotal = summary.AvailablePoints;
                vm.MonthlyDelta = summary.MonthlyDelta;
                vm.ToNextReward = summary.ToNextReward;
                // Kataloq boşdursa «Növbəti mükafat: 0» YAZILMIR — mövcud olmayan hədəfin
                // tutulduğunu deyərdi. Status sətri həmin sıranı gizlədir, balans qalır.
                vm.PointsStatus = summary.NextRewardCost is null
                    ? "Mükafat kataloqu boşdur — növbəti mükafat hədəfi göstərilmir."
                    : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_POINTS_LOAD_FAILED emp={Emp}", ctx.EmployeeId);
            await ApplyOnUiAsync(() =>
            {
                // Sıfır QƏSDƏN göstərilmir: «0 xal» işçiyə qazandığının itdiyini deyərdi.
                vm.PointsTotal = 0;
                vm.MonthlyDelta = 0;
                vm.ToNextReward = 0;
                vm.PointsStatus = "Xal balansı yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 6) NÖVBƏ TƏHVİLİ QEYDLƏRİ
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>ShiftHandoffUseCase.PendingForEmployeeAsync</c>.
    /// <para>
    /// <b>Süzgəclər BURADA TƏKRARLANMIR.</b> «Öz qeydim deyil» və görünmə pəncərəsi
    /// (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>) əvvəl məhz bu metodda yazılmışdı — yəni qayda
    /// həm oxu ekranında, həm də (yazma yolu gələndə) use case-də yaşamalı olacaqdı və biri
    /// dəyişəndə digəri sükutla köhnələrdi. İndi hər ikisi
    /// <see cref="ShiftHandoffUseCase"/>-dədir (Python <c>pending_for_employee</c> ilə eyni
    /// bölgü); loader yalnız sətri EKRAN formatına çevirir.
    /// </para>
    /// </summary>
    private async Task LoadHandoffNotesAsync(EmployeeHomeViewModel vm, KioskHomeContext ctx, CancellationToken ct)
    {
        try
        {
            if (ctx.StoreId is not Guid storeId)
            {
                // Təhvil qeydi MAĞAZANIN növbə sırasına aiddir — mağaza bilinmirsə tenant
                // miqyasında oxumaq başqa filialın kassa vəziyyətini sızdırardı.
                await ApplyOnUiAsync(() =>
                {
                    vm.HandoffNotes.Clear();
                    vm.HandoffStatus = "Terminal mağazaya bağlanmayıb — təhvil qeydləri göstərilmir.";
                }).ConfigureAwait(false);
                return;
            }

            var useCase = Required<ShiftHandoffUseCase>("Növbə təhvili");
            var notes = await useCase
                .PendingForEmployeeAsync(ctx.Scope, storeId, ctx.EmployeeId, ct)
                .ConfigureAwait(false);

            var rows = notes
                .Take(MaxCardRows)
                .Select(n => new HandoffNote(
                    // K-17: sətir əvvəl YALNIZ göstərmə mətni daşıyırdı — ID olmadığı üçün
                    // «Qəbul edirəm» əmri konkret qeydə bağlana bilmirdi.
                    Id: n.Id,
                    TimeLabel: n.CreatedAt.ToLocalTime().ToString("dd.MM · HH:mm", CultureInfo.InvariantCulture),
                    Text: n.Note))
                .ToList();

            await ApplyOnUiAsync(() =>
            {
                vm.HandoffNotes.Clear();
                foreach (var r in rows) vm.HandoffNotes.Add(r);
                vm.HandoffStatus = rows.Count == 0 ? "Qəbul gözləyən təhvil qeydi yoxdur." : "";
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "KIOSK_HOME_HANDOFF_LOAD_FAILED store={Store}", ctx.StoreId);
            await ApplyOnUiAsync(() =>
            {
                vm.HandoffNotes.Clear();
                vm.HandoffStatus = "Təhvil qeydləri yüklənmədi: " + Explain(ex);
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Kartda göstərilən maksimum sətir — kiosk kartı sürüşdürülmür, artıq sətirlər
    /// yalnız kartı sıxardı. Açıq növbə/elan kartları ilə eyni tavan.</summary>
    private const int MaxCardRows = 5;


    // ─────────────────────────────────────────────────────────────────────────
    // KÖMƏKÇİLƏR
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Servis qeydiyyatdan keçməyibsə AÇIQ istisna — <c>null</c> qaytarıb boş kart
    /// göstərmək səbəbi gizlədərdi.</summary>
    private T Required<T>(string cardName) where T : class =>
        _sp.GetService<T>() ?? throw new InvalidOperationException(
            $"{cardName} məlumat mənbəyi ({typeof(T).Name}) tətbiqdə qeydiyyatdan keçməyib.");

    /// <summary>Server vaxtı. <c>IServerClock</c> yoxdursa istisna atılır — lokal saata
    /// sükutla keçmək etiraz müddəti sayğacını yanlış göstərə bilər (hüquqi risk).</summary>
    private async Task<(DateTimeOffset Now, TimeTrustLevel Trust)> NowAsync(CancellationToken ct)
    {
        var clock = Required<IServerClock>("Vaxt");
        return await clock.NowAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Xətanın istifadəçiyə göstərilən qısa səbəbi. Stack trace UI-a ÇIXMIR —
    /// tam detal <see cref="ILogger"/>-a yazılır.</summary>
    /// <summary>
    /// Kart başlığındakı səbəb mətni.
    ///
    /// <para>
    /// <b>Nə sınmışdı (QA qaçışında ölçüldü, 2026-09-22).</b> Son iki budaq <c>ex.Message</c>-i
    /// OLDUĞU KİMİ göstərirdi və şəxsi kabinetdə istifadəçi bunu oxuyurdu:
    /// «Elanlar yüklənmədi: XX000: (EMAXCONNSESSION) max clients reached in session mode —
    /// pool_size: 15». Bu, ingiliscə baza daxili mətnidir; nə oxunur, nə də nə etmək
    /// lazım olduğunu deyir. Həmin naxış bu faylda DOQQUZ kartda işlənirdi.
    /// </para>
    ///
    /// <para>
    /// <see cref="UserFacingError"/> siyasəti onsuz da mövcud idi: texniki istisna →
    /// azərbaycanca ümumi mətn, bağlantı limiti → nə etməli, öz mesajlarımız isə olduğu
    /// kimi. Burada təkrar yazmaq əvəzinə həmin siyasət çağırılır.
    /// </para>
    /// </summary>
    private static string Explain(Exception ex) => ex switch
    {
        NotSupportedException => "bu quraşdırmada dəstəklənmir.",
        TimeoutException => "server cavab vermədi.",
        _ => UserFacingError.Describe(ex),
    };

    /// <summary>
    /// VM-ə toxunuşu UI thread-inə köçürür. <see cref="Application.Current"/> <c>null</c>
    /// olduqda (vahid testlər — WPF Application yoxdur) sinxron icra olunur.
    /// </summary>
    private static Task ApplyOnUiAsync(Action apply)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            apply();
            return Task.CompletedTask;
        }
        return dispatcher.InvokeAsync(apply, DispatcherPriority.Normal).Task;
    }
}
