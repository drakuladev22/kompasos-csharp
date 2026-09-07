#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 3 — Gündəlik Mağaza Tabeli use case-i (Mağaza Menecerinin ƏSAS gündəlik işi).
///
/// <para>
/// <b>Niyə lazım oldu:</b> <see cref="DailyAttendanceSheet"/> aqreqatı və onun portları
/// mövcud idi, lakin ARADA heç nə yox idi — nə use case, nə repo, nə ekran. Yəni sistem
/// tabeli MODELLƏŞDİRİRDİ, amma HEÇ VAXT yaratmırdı.
/// </para>
///
/// <para>
/// <b>Ön-doldurma yazmır.</b> <see cref="OpenAsync"/> tabeli faktlarla doldurub qaytarır,
/// bazaya TOXUNMUR. Sətir yalnız menecer bir şey etdikdə (qeyd/təsdiq) yaranır — əks halda
/// hər səhifə açılışı «tabel mövcuddur» kimi izlər buraxardı və HR-ın «neçə mağaza tabel
/// açmayıb» hesabatı yalan danışardı.
/// </para>
///
/// <para>
/// <b>İcazə yoxlaması burada, UI-da DEYİL.</b> UI qatı düymələri gizlədir, amma qadağanı
/// tətbiq edən yer bu sinifdir — ekranı yan keçən skript və ya gələcək API də eyni qapıdan
/// keçməlidir (CLAUDE.md: «görmək = səlahiyyət» UI qaydası, məcburiyyət isə domendə).
/// </para>
/// </summary>
public sealed class DailyAttendanceSheetUseCase
{
    private readonly IDailyAttendanceSheetRepository _sheets;
    private readonly IAttendanceFactProvider _facts;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher _events;

    public DailyAttendanceSheetUseCase(
        IDailyAttendanceSheetRepository sheets,
        IAttendanceFactProvider facts,
        IPermissionService permissions,
        IServerClock clock,
        IAuditLog audit,
        IDomainEventDispatcher events)
    {
        _sheets = sheets;
        _facts = facts;
        _permissions = permissions;
        _clock = clock;
        _audit = audit;
        _events = events;
    }

    private static readonly string FillKey = PermissionCatalog.DbKey(Permission.CanFillDailyAttendance);
    private static readonly string DualControlKey =
        PermissionCatalog.DbKey(Permission.CanApproveDualControlOverride);

    // ───────────────────────────── açılış ─────────────────────────────

    /// <summary>
    /// Günün tabelini qaytarır — mövcuddursa bazadan, yoxdursa YENİ (yazılmamış) aqreqat.
    /// Təsdiqlənməmiş tabel hər dəfə cari faktlarla YENİDƏN doldurulur; təsdiqlənmiş tabel
    /// isə olduğu kimi qalır (imzanın altındakı məzmun dəyişməməlidir).
    /// </summary>
    public async Task<DailyAttendanceSheet> OpenAsync(
        TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Gündəlik tabel BİR şirkətin sənədidir — Root scope ilə açıla bilməz.");

        var sheet = await _sheets.GetForDayAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false)
                    ?? new DailyAttendanceSheet(
                        Guid.NewGuid(), tenantScope.TenantId, storeId, sheetDate);

        if (!sheet.IsConfirmed)
        {
            var facts = await _facts.FactsForAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false);
            sheet.Prefill(DailyAttendanceExtensions.BuildLines(facts));
        }
        return sheet;
    }

    // ───────────────────────────── qeydlər ─────────────────────────────

    /// <summary>Bir sətrə menecer qeydi + ümumi qeyd — tək yazı əməliyyatı.</summary>
    public async Task<DailyAttendanceSheet> AnnotateAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, DateOnly sheetDate,
        Guid employeeId, string note, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, FillKey,
            "Gündəlik tabelə qeyd yazmaq üçün «can_fill_daily_attendance» səlahiyyəti tələb olunur.", ct)
            .ConfigureAwait(false);

        var sheet = await OpenAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false);
        sheet.Annotate(employeeId, note);
        await _sheets.SaveAsync(tenantScope, sheet, ct).ConfigureAwait(false);

        // Aktor `actor_id`-yə, HƏDƏF isə action açarına gedir. Əvvəl aktor kimi İŞÇİ
        // yazılırdı: audit «kim etdi» sualına səhv cavab verirdi və qeydi yazan menecer
        // izdən tamamilə çıxırdı. Qonşu `SetManagerNoteAsync` onsuz da bu naxışdadır.
        await _audit.WriteAsync($"attendance_sheet.annotate:{employeeId}", actorId, tenantScope, ct).ConfigureAwait(false);
        return sheet;
    }

    /// <summary>Tabelin ümumi qeydi (bütün günə aid izah).</summary>
    public async Task<DailyAttendanceSheet> SetManagerNoteAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, DateOnly sheetDate,
        string note, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, FillKey,
            "Gündəlik tabelə qeyd yazmaq üçün «can_fill_daily_attendance» səlahiyyəti tələb olunur.", ct)
            .ConfigureAwait(false);

        var sheet = await OpenAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false);
        sheet.SetManagerNote(note);
        await _sheets.SaveAsync(tenantScope, sheet, ct).ConfigureAwait(false);

        await _audit.WriteAsync("attendance_sheet.note", actorId, tenantScope, ct).ConfigureAwait(false);
        return sheet;
    }

    // ───────────────────────────── təsdiq ─────────────────────────────

    /// <summary>
    /// Tabeli imzalayır.
    /// <para>
    /// <b>Vaxt SERVERDƏN gəlir, menecerin klik anından DEYİL</b> — iş masasının saatı
    /// dəyişdirilərək imza tarixi geriyə çəkilə bilməz (CLAUDE.md-dəki eyni prinsip
    /// cərimə hesablamasında da tətbiq olunur).
    /// </para>
    /// </summary>
    public async Task<DailyAttendanceSheet> ConfirmAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, DateOnly sheetDate,
        CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, FillKey,
            "Tabeli təsdiqləmək üçün «can_fill_daily_attendance» səlahiyyəti tələb olunur.", ct)
            .ConfigureAwait(false);

        var sheet = await OpenAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false);
        var (serverNow, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        sheet.Confirm(actorId, serverNow.ToUniversalTime());
        await _sheets.SaveAsync(tenantScope, sheet, ct).ConfigureAwait(false);

        await _audit.WriteAsync("attendance_sheet.confirm", actorId, tenantScope, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(sheet.CollectEvents(), ct).ConfigureAwait(false);
        return sheet;
    }

    /// <summary>
    /// İmzalanmış tabeli geri açır — İKİ ŞƏXS + MƏCBURİ SƏBƏB.
    /// <para>
    /// <b>Niyə iki ayrı səlahiyyət yoxlanır:</b> <c>requestedBy</c> tabeli dolduran
    /// menecerdir (<c>can_fill_daily_attendance</c>), <c>approvedBy</c> isə override-i
    /// təsdiqləyən ikinci şəxsdir (<c>can_approve_dual_control_override</c>). Eyni adamın
    /// hər iki rolu daşıması aqreqatda AYRICA bloklanır — səlahiyyət yoxlaması təkbaşına
    /// kifayət deyil, çünki bir nəfər hər iki flag-ə sahib ola bilər.
    /// </para>
    /// </summary>
    public async Task<DailyAttendanceSheet> ReopenAsync(
        TenantScope tenantScope, Guid requestedBy, Guid approvedBy,
        Guid storeId, DateOnly sheetDate, string reason, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, requestedBy, FillKey,
            "Tabelin yenidən açılmasını yalnız tabeli dolduran şəxs tələb edə bilər.", ct)
            .ConfigureAwait(false);
        await RequireAsync(tenantScope, approvedBy, DualControlKey,
            "Təsdiqi geri almaq üçün ikinci şəxsin «can_approve_dual_control_override» səlahiyyəti tələb olunur.", ct)
            .ConfigureAwait(false);

        var sheet = await _sheets.GetForDayAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Bu gün üçün təsdiqlənmiş tabel tapılmadı.");

        var (serverNow, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        sheet.Reopen(requestedBy, approvedBy, reason, serverNow.ToUniversalTime());

        await _sheets.SaveAsync(tenantScope, sheet, ct).ConfigureAwait(false);
        await _audit.WriteAsync("attendance_sheet.reopen", requestedBy, tenantScope, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(sheet.CollectEvents(), ct).ConfigureAwait(false);

        // Geri açılan tabel yenidən CARİ faktlarla doldurulur — səhvin düzəldilməsi məhz
        // bunun üçündür. Sətirlər yazılmır; menecer nəticəni görüb yenidən imzalayır.
        var facts = await _facts.FactsForAsync(tenantScope, storeId, sheetDate, ct).ConfigureAwait(false);
        sheet.Prefill(DailyAttendanceExtensions.BuildLines(facts));
        return sheet;
    }

    // ───────────────────────────── köməkçi ─────────────────────────────

    /// <summary>
    /// Təsdiqlənməmiş tabellər — HR xəbərdarlığı üçün.
    /// </summary>
    public Task<IReadOnlyList<DailyAttendanceSheet>> ListUnconfirmedAsync(
        TenantScope tenantScope, DateOnly upToInclusive, CancellationToken ct = default) =>
        _sheets.ListUnconfirmedAsync(tenantScope, upToInclusive, ct);

    private async Task RequireAsync(
        TenantScope tenantScope, Guid actorId, string permissionKey, string message, CancellationToken ct)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var allowed = await _permissions
            .HasPermissionAsync(tenantScope, actorId, permissionKey, ct).ConfigureAwait(false);
        if (!allowed) throw new UnauthorizedAccessException(message);
    }
}
