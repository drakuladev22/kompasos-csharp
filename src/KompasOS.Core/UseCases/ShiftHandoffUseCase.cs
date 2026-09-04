using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;   // TimeTrustLevel
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ShiftHandoff;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 Faza 5.3 — növbə təhvili qeydinin YAZILMASI və QƏBULU
/// (Python <c>application/use_cases/shift_handoff.py</c> köçürməsi).
///
/// <para>
/// <b>Niyə ayrıca use case, <see cref="MorningCheckInUseCase"/>-in metodu deyil:</b>
/// «işə başladım» axını işçinin ÖZ davamiyyət sətrini yaradır — kamera təsdiqi, NTP, gecikmə
/// hesabı oradadır. Təhvil isə MAĞAZANIN növbə sırasına aid, təsdiq tələb ETMƏYƏN ayrı
/// axındır. Metod kimi əlavə edilsəydi, gecikmə hesabındakı bir xəta təhvil qeydini də
/// udardı və əksinə.
/// </para>
///
/// <para>
/// <b>SƏLAHİYYƏT FLAG-I YOXDUR — və bu qəsdlidir.</b> Təhvil qeydini yazan da, qəbul edən də
/// ADİ işçidir; flag tələb etmək «öz növbəni təhvil vermək üçün icazə lazımdır» demək olardı.
/// Əvəzinə İKİ STRUKTUR şərt var:
/// <list type="number">
/// <item>işçi yalnız ÖZ mağazasına toxuna bilər — <see cref="StoreScope"/> assert-i (kiosk
/// terminalı <c>SingleStore</c> scope-u ilə çağırır, yəni başqa filialın təhvil sırasına
/// qeyd yazmaq struktur olaraq mümkün deyil);</item>
/// <item>öz qeydini özü qəbul edə bilməz — qayda AQREQATDADIR
/// (<see cref="ShiftHandoffNote.Acknowledge"/>) və DB şərti UPDATE-i ilə də bağlanır.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Görünmə pəncərəsi və «öz qeydim deyil» süzgəci BURADADIR</b>
/// (<see cref="PendingForEmployeeAsync"/>), UI-da və SQL-də deyil: biri Root parametrindən
/// (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>), digəri cari işçidən asılıdır. İki yerdə yaşasaydı
/// biri dəyişəndə digəri sükutla köhnələrdi (Python-dakı eyni bölgü).
/// </para>
/// </summary>
public sealed class ShiftHandoffUseCase
{
    /// <summary>
    /// Bir oxunuşda gətirilən qeyd sayının tavanı.
    /// <para>
    /// <b><c>system_limits</c> açarı DEYİL və bu qəsdlidir:</b> qeydlərin sayını FAKTİKİ olaraq
    /// görünmə pəncərəsi (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>, Root parametri) məhdudlaşdırır.
    /// Bu ədəd yalnız patoloji halda (bir növbədə onlarla qeyd) sorğunun sonsuz böyüməsinin
    /// qarşısını alan riyazi tavandır. Pəncərə və «öz qeydim deyil» süzgəcləri SQL-dən SONRA
    /// tətbiq olunduğu üçün tavan ekranda göstərilən sətir sayından BÖYÜKDÜR — dar tavan bir
    /// neçə öz qeydi ucbatından görünməli qeydi kəsərdi.
    /// </para>
    /// </summary>
    public const int MaxOpenNotesFetched = 50;

    private readonly IShiftHandoffNoteRepository _notes;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly ISystemLimits? _limits;

    public ShiftHandoffUseCase(
        IShiftHandoffNoteRepository notes,
        IServerClock clock,
        IAuditLog audit,
        ISystemLimits? limits = null)
    {
        _notes = notes ?? throw new ArgumentNullException(nameof(notes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        // Opsional: portsuz qurulmada Root defoltları (`DefaultLimits`) tətbiq olunur.
        // Fail-open riski YOXDUR — hər iki limit yalnız GÖRÜNMƏ/uzunluq həddidir, icazə deyil.
        _limits = limits;
    }

    // ────────────────────────────── OXU ────────────────────────────── //

    /// <summary>
    /// İşçiyə göstəriləcək (hələ qəbul edilməmiş) təhvil qeydləri.
    /// <para>
    /// ÜÇ SÜZGƏC: mağaza + qəbul edilməmiş (repo/SQL), görünmə pəncərəsi + «öz qeydim deyil»
    /// (burada). Sonuncu ikisi SQL-ə köçürülsəydi eyni qayda iki yerdə yaşayardı və Root həddi
    /// dəyişəndə artıq yazılmış qeydlər sükutla köhnə qaydaya tabe qalardı.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ShiftHandoffNote>> PendingForEmployeeAsync(
        TenantScope scope, Guid storeId, Guid employeeId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var hours = await VisibilityHoursAsync(scope, ct).ConfigureAwait(false);
        var rows = await _notes
            .ListOpenForStoreAsync(scope, storeId, MaxOpenNotesFetched, ct)
            .ConfigureAwait(false);

        return rows
            .Where(n => n.AuthorEmployeeId != employeeId && n.IsVisibleAt(now, hours))
            .ToList();
    }

    // ────────────────────────────── YAZMA ────────────────────────────── //

    /// <summary>
    /// Növbəni bitirən işçi qeyd qoyur — İSTƏYƏ BAĞLI addımdır.
    /// <para>
    /// <b>Etibarsız server saatı ilə qeyd YAZILMIR.</b> Qeydin görünmə pəncərəsi
    /// <c>created_at</c>-dan hesablanır: sürüşmüş saatla yazılan qeyd növbəti işçinin
    /// ekranında ÜMUMİYYƏTLƏ görünməyə bilər (gələcək tarixli sətir görünmür). Yəni qəbul
    /// etmək sükutla itən qeyd deməkdir; imtina isə ekranda səbəbi ilə görünür.
    /// </para>
    /// </summary>
    /// <param name="actorStoreScope">Kiosk terminalının mağaza sahəsi — başqa filialın növbə
    /// sırasına qeyd yazmaq təhvil zəncirini yalançı edərdi (orada heç kim işləməyib).</param>
    public async Task<ShiftHandoffResult> LeaveNoteAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid storeId, Guid employeeId, string note,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "shift_handoff.note.leave");

        var scope = TenantScope.Create(tenantId);
        var maxLength = await NoteMaxCharsAsync(scope, ct).ConfigureAwait(false);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftHandoffResult(ShiftHandoffOutcome.UntrustedClock, null, maxLength);

        // Uzunluq həddi AQREQATDA da yoxlanılır (konstruktor) — burada yalnız NƏTİCƏNİ
        // ayırd etmək üçün öncədən baxılır: «boş» və «çox uzun» ekranda fərqli cavablardır,
        // istisna mətnini parçalamaq isə kövrək olardı.
        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length < ShiftHandoffNote.MinNoteLength)
            return new ShiftHandoffResult(ShiftHandoffOutcome.EmptyNote, null, maxLength);
        if (cleaned.Length > maxLength)
            return new ShiftHandoffResult(ShiftHandoffOutcome.NoteTooLong, null, maxLength);

        var entry = new ShiftHandoffNote(
            noteId: Guid.NewGuid(),
            tenantId: tenantId,
            storeId: storeId,
            authorEmployeeId: employeeId,
            note: cleaned,
            // İş günü SERVER vaxtından götürülür — lokal saat heç yerdə çağırılmır.
            workDate: DateOnly.FromDateTime(now.UtcDateTime),
            createdAt: now,
            maxLength: maxLength);

        await _notes.InsertAsync(entry, ct).ConfigureAwait(false);

        // MƏTNİN ÖZÜ audit izinə DÜŞMÜR, yalnız uzunluğu: qeyd kassa məbləği kimi həssas
        // məlumat daşıya bilər və audit jurnalı ondan GENİŞ auditoriyaya açıqdır
        // (`can_view_audit_log`). Mətn öz cədvəlində qalır və RLS ilə qorunur.
        await _audit
            .WriteAsync($"shift_handoff.note.left:{entry.Id}:len={entry.Note.Length}", employeeId, scope, ct)
            .ConfigureAwait(false);

        return new ShiftHandoffResult(ShiftHandoffOutcome.Ok, entry, maxLength);
    }

    /// <summary>
    /// Növbəti işçi <c>[Qəbul edirəm]</c> düyməsini basır — KONKRET qeydə yazılır
    /// (toplu qəbul YOXDUR: təhvil-qəbul hər sətir üçün ayrıca faktdır).
    /// <para>
    /// <b>Etibarsız saatla qəbul YAZILMIR:</b> <c>acknowledged_at</c> «kim, nə vaxt təhvil
    /// aldı» sualının hüquqi cavabıdır — saxta zaman damğası ilə yazılsa, mübahisədə sübut
    /// dəyəri olmazdı.
    /// </para>
    /// </summary>
    public async Task<ShiftHandoffResult> AcknowledgeAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid noteId, Guid employeeId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        var maxLength = await NoteMaxCharsAsync(scope, ct).ConfigureAwait(false);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ShiftHandoffResult(ShiftHandoffOutcome.UntrustedClock, null, maxLength);

        var entry = await _notes.GetByIdAsync(scope, noteId, ct).ConfigureAwait(false);
        if (entry is null || entry.TenantId != tenantId)
            return new ShiftHandoffResult(ShiftHandoffOutcome.NotFound, null, maxLength);

        // Öz mağazasının qeydini qəbul edir: başqa filialın təhvilini «qəbul etmək» mənasız,
        // lakin auditdə İZ QOYAN əməliyyatdır — «kim təhvil aldı» sualı yalan cavab alardı.
        actorStoreScope.Assert(entry.StoreId, "shift_handoff.note.acknowledge");

        // Qaydalar AQREQATDA yaşayır; burada yalnız hansı nəticənin qaytarılacağı seçilir.
        if (entry.IsAcknowledged)
            return new ShiftHandoffResult(ShiftHandoffOutcome.AlreadyAcknowledged, entry, maxLength);
        if (entry.AuthorEmployeeId == employeeId)
            return new ShiftHandoffResult(ShiftHandoffOutcome.SelfAcknowledge, entry, maxLength);

        // Defense-in-depth: eyni qaydaları aqreqatın özü də yoxlayır (port birbaşa
        // çağırılsaydı belə keçməzdi).
        entry.Acknowledge(employeeId, now);

        // YARIŞIN HƏQİQİ QAPAĞI şərti UPDATE-dir: yuxarıdakı oxu ilə bu yazı arasında başqa
        // terminal eyni qeydi qəbul edə bilər. `false` = biz uduzduq — üzərinə YAZMIRIQ.
        var won = await _notes
            .TryAcknowledgeAsync(scope, noteId, employeeId, now, ct)
            .ConfigureAwait(false);
        if (!won)
        {
            await _audit
                .WriteAsync($"shift_handoff.note.acknowledge.race_lost:{noteId}", employeeId, scope, ct)
                .ConfigureAwait(false);
            return new ShiftHandoffResult(ShiftHandoffOutcome.AlreadyAcknowledged, entry, maxLength);
        }

        await _audit
            .WriteAsync($"shift_handoff.note.acknowledged:{noteId}:author={entry.AuthorEmployeeId}",
                employeeId, scope, ct)
            .ConfigureAwait(false);

        return new ShiftHandoffResult(ShiftHandoffOutcome.Ok, entry, maxLength);
    }

    // ────────────────────────────── Root parametrləri ────────────────────────────── //

    /// <summary>Qeydin maksimum uzunluğu (<c>SHIFT_HANDOFF_NOTE_MAX_CHARS</c>). Qüsurlu
    /// (≤0) dəyər defolta düşür — sıfır tavan qeyd yazmağı BÜTÜNLÜKLƏ bloklardı.</summary>
    private Task<int> NoteMaxCharsAsync(TenantScope scope, CancellationToken ct) =>
        LimitAsync(scope, SystemLimitKey.ShiftHandoffNoteMaxChars, ct);

    /// <summary>Görünmə pəncərəsi (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>). Qüsurlu dəyər
    /// defolta düşür — sıfır pəncərə bütün qeydləri sükutla gizlədərdi.</summary>
    private Task<int> VisibilityHoursAsync(TenantScope scope, CancellationToken ct) =>
        LimitAsync(scope, SystemLimitKey.ShiftHandoffVisibilityHours, ct);

    private async Task<int> LimitAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct)
    {
        var fallback = FallbackInt(key);
        if (_limits is null) return fallback;
        var value = await _limits.GetIntAsync(scope, key, ct).ConfigureAwait(false);
        return value > 0 ? value : fallback;
    }

    /// <summary>SPEC defoltu. Sabit ədəd BURADA YARADILMIR — hər limitin tək mənbəyi
    /// <see cref="DefaultLimits"/>-dir; ikinci nüsxə biri dəyişəndə sükutla köhnə qalardı.
    /// Cədvəldə olmayan açar KOD SƏHVİdir və açıq dayanır (sükutla 0 = bloklanmış kart).</summary>
    private static int FallbackInt(SystemLimitKey key)
    {
        var raw = DefaultLimits.Get(key);
        if (raw is not null &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
            return parsed;

        throw new InvalidOperationException(
            $"«{key}» üçün defolt hədd tapılmadı — növbə təhvili qeydləri emal edilə bilmir.");
    }
}

/// <summary>
/// Təhvil qeydi əməliyyatının nəticəsi. <b>Enum adı ekrana ÇIXMIR</b> — çağıran qat onu
/// Azərbaycanca mətnə çevirir.
/// </summary>
public enum ShiftHandoffOutcome
{
    Ok = 0,
    /// <summary>Server vaxtı doğrulanmayıb — qeyd/qəbul yazılmadı.</summary>
    UntrustedClock = 1,
    /// <summary>Qeyd tapılmadı (və ya başqa tenant-a aiddir).</summary>
    NotFound = 2,
    /// <summary>Boş qeyd — DB CHECK-i ilə eyni qayda.</summary>
    EmptyNote = 3,
    /// <summary>Root həddindən uzun qeyd.</summary>
    NoteTooLong = 4,
    /// <summary>Qeydi başqa işçi artıq qəbul edib (yarışı uduzmaq da bura düşür).</summary>
    AlreadyAcknowledged = 5,
    /// <summary>İşçi öz yazdığı qeydi qəbul etməyə çalışdı.</summary>
    SelfAcknowledge = 6,
}

/// <param name="MaxNoteLength">Cari Root həddi — «çox uzundur» mesajında GÖSTƏRİLİR ki,
/// işçi neçə simvola qədər qısaltmalı olduğunu bilsin.</param>
public sealed record ShiftHandoffResult(
    ShiftHandoffOutcome Outcome, ShiftHandoffNote? Note, int MaxNoteLength);
