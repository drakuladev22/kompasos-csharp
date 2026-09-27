using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// FAZA 6 — rəsmi bayram təqviminin İDARƏ EDİLMƏSİ.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="IHolidayCalendar"/> oxu portu, Postgres oxucusu və
/// <c>public_holidays</c> DDL-i yazılmışdı, gün sayımına da bağlanmışdı — LAKİN cədvələ
/// sətir SALAN heç bir yol yox idi (iki oxu, sıfır yazı). Yəni bayram dəstəyi
/// HƏRƏKƏTSİZ qalırdı: nə ekran, nə port.
/// </para>
///
/// <para>
/// <b>Niyə yazı portu OXU portundan AYRIDIR:</b> <see cref="IHolidayCalendar"/>-ı
/// <c>AnnualLeaveEntitlementService</c> istifadə edir — hesablama qatının bayram YAZMAQ
/// imkanı OLMAMALIDIR. Tək geniş port hesablamaya təsadüfən yazma imkanı verərdi.
/// </para>
///
/// <para>
/// <b>KEÇMİŞ TARİXƏ bayram əlavə etmək TƏSDİQLƏNMİŞ məzuniyyəti GERİ HESABLAMIR.</b>
/// Təsdiq anında çıxılan gün sayı sorğunun üzərində dondurulur
/// (<c>annual_leave_requests.deducted_days</c>) və balans artıq azaldılıb. Bu, qəsdəndir:
/// keçmişə görə balansı avtomatik düzəltmək təsdiqlənmiş qərarı sonradan dəyişmək
/// olardı. Düzəliş lazımdırsa HR balans sətrini əl ilə düzəldir — və bu, audit izi
/// buraxır. Ekran bunu AÇIQ yazır ki, HR avtomatik qaytarma gözləməsin.
/// </para>
/// </summary>
public sealed class HolidayCalendarUseCase
{
    /// <summary>DB <c>CHECK</c>-inin güzgüsü — qısa ad bazadan geri dönərdi.</summary>
    public const int MinTitleLength = 2;

    private readonly IHolidayCalendarWriter _writer;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher? _events;
    private readonly IServerClock? _clock;

    /// <param name="events">
    /// Opsional — bildiriş ƏLAVƏDİR: dispatcher yoxdursa bayram yenə saxlanılır, sadəcə
    /// işçilərə bildiriş getmir. Dispatcher emalçı xətasını udur və jurnala yazır, yəni
    /// bildiriş uğursuzluğu bayramın əlavəsini geri qaytarmır.
    /// </param>
    /// <param name="clock">Hadisənin vaxtı üçün (TIME-1). Yoxdursa hadisə yayılmır.</param>
    public HolidayCalendarUseCase(
        IHolidayCalendarWriter writer, IPermissionService permissions, IAuditLog audit,
        IDomainEventDispatcher? events = null,
        IServerClock? clock = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _events = events;
        _clock = clock;
    }

    /// <summary>Bir ilin bayramları (idarəetmə siyahısı — ad və «keçirilmiş» nişanı ilə).</summary>
    public Task<IReadOnlyList<PublicHoliday>> ListYearAsync(
        TenantScope scope, int year, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        return _writer.ListYearAsync(scope, year, ct);
    }

    /// <summary>
    /// Bayram əlavə edir.
    /// <para>
    /// Ad UZUNLUĞU burada da yoxlanılır (DB <c>CHECK</c>-i onsuz da rədd edərdi, lakin
    /// səbəbi qaytarmazdı və istifadəçi yazdığını itirərdi).
    /// </para>
    /// </summary>
    public async Task<HolidayResult> AddAsync(
        TenantScope scope, Guid actorId, DateOnly date, string titleAz, bool isObserved,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        if (!await AllowedAsync(scope, actorId, "holiday.add", ct).ConfigureAwait(false))
            return new HolidayResult(HolidayOutcome.PermissionDenied,
                "Bayram təqvimini dəyişmək üçün «illik məzuniyyət balansını idarə et» səlahiyyəti tələb olunur.");

        var title = (titleAz ?? string.Empty).Trim();
        if (title.Length < MinTitleLength)
            return new HolidayResult(HolidayOutcome.InvalidTitle,
                $"Bayramın adı ən azı {MinTitleLength} simvol olmalıdır.");

        var added = await _writer.AddAsync(scope, date, title, isObserved, actorId, ct).ConfigureAwait(false);
        if (!added)
            // Təkrar tarix XƏTA DEYİL, lakin «əlavə edildi» də demək olmaz — HR eyni günü
            // iki fərqli adla yazmağa çalışırsa, hansının qaldığını bilməlidir.
            return new HolidayResult(HolidayOutcome.AlreadyExists,
                $"{date:dd.MM.yyyy} artıq təqvimdədir — əvvəlcə silin, sonra yenidən əlavə edin.");

        await _audit.WriteAsync($"holiday.added:{date:yyyy-MM-dd}:{title}", actorId, scope, ct)
            .ConfigureAwait(false);

        // Hadisə YAZIDAN və AUDİTDƏN SONRA — geri qaytarılmış əlavə haqqında bildiriş getməsin.
        // Vaxt SERVER saatındandır (TIME-1: domen DateTimeOffset.Now çağırmır); saat portu
        // yoxdursa hadisə yayılmır — bildiriş əlavədir, uydurma vaxtla yazılmır.
        if (_events is not null && _clock is not null)
        {
            var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(
                new[] { new HolidayAddedEvent(scope.TenantId, date, title, actorId, now) },
                ct).ConfigureAwait(false);
        }

        return new HolidayResult(HolidayOutcome.Ok, $"{date:dd.MM.yyyy} — «{title}» əlavə edildi.");
    }

    /// <summary>
    /// Bayramı silir. <b>Silmək gün sayımını dərhal dəyişir</b> — bundan sonrakı təsdiqlərdə
    /// həmin gün İŞ GÜNÜ sayılacaq, ona görə audit izi məcburidir.
    /// </summary>
    public async Task<HolidayResult> RemoveAsync(
        TenantScope scope, Guid actorId, DateOnly date, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        if (!await AllowedAsync(scope, actorId, "holiday.remove", ct).ConfigureAwait(false))
            return new HolidayResult(HolidayOutcome.PermissionDenied,
                "Bayram təqvimini dəyişmək üçün səlahiyyətiniz yoxdur.");

        var removed = await _writer.RemoveAsync(scope, date, ct).ConfigureAwait(false);
        if (!removed)
            return new HolidayResult(HolidayOutcome.NotFound,
                $"{date:dd.MM.yyyy} təqvimdə tapılmadı.");

        await _audit.WriteAsync($"holiday.removed:{date:yyyy-MM-dd}", actorId, scope, ct)
            .ConfigureAwait(false);
        return new HolidayResult(HolidayOutcome.Ok, $"{date:dd.MM.yyyy} təqvimdən silindi.");
    }

    private async Task<bool> AllowedAsync(
        TenantScope scope, Guid actorId, string operation, CancellationToken ct)
    {
        var ok = await _permissions.HasPermissionAsync(
            scope, actorId, PermissionCatalog.DbKey(Permission.CanManageLeaveBalances), ct)
            .ConfigureAwait(false);

        if (!ok)
            // Rədd edilən cəhd də AUDİT-ə düşür: «kim təqvimi dəyişməyə çalışdı» sualı
            // sonradan verilə bilər və cavabsız qalmamalıdır.
            await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);

        return ok;
    }
}

public enum HolidayOutcome
{
    Ok = 0,
    PermissionDenied = 1,
    InvalidTitle = 2,

    /// <summary>Həmin tarix artıq təqvimdədir (PK: <c>tenant_id, holiday_date</c>).</summary>
    AlreadyExists = 3,
    NotFound = 4,
}

public sealed record HolidayResult(HolidayOutcome Outcome, string MessageAz)
{
    public bool Succeeded => Outcome == HolidayOutcome.Ok;
}
