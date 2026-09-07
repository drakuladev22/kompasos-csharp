using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FAZA 6 / Y-24 + Y-25 — icazə kvotası üçün lazım olan FAKTLARI oxuyan port.
///
/// <para>
/// <b>Niyə TƏK port, üç ayrı deyil:</b> hər üç sual (fasilə növü, günün sayğacı, ayın
/// cəmi) EYNİ qərar anında — icazə açılışında — verilir və heç birinin müstəqil çağıranı
/// yoxdur. Üç port yaratsaydıq, <c>LeaveVerificationUseCase</c>-in konstruktoru üç
/// asılılıq artardı və hər test qoşqusu üçünü də yazmalı olardı; nə oxunuşlar, nə də
/// ömürləri fərqlidir.
/// </para>
///
/// <para>
/// <b>Bu port QƏRAR VERMİR</b> — yalnız faktı qaytarır. Qərar
/// <see cref="LeaveQuotaPolicy"/>-dədir (saf funksiya, hər sərhəd halı test olunub).
/// </para>
/// </summary>
public interface ILeaveQuotaReader : IStoreTimeZoneReader
{
    /// <summary>
    /// İcazə növünün sistem fasiləsi olub-olmaması (<c>leave_types.break_kind</c>).
    /// Növ tapılmasa və ya <c>break_kind</c> NULL olsa <see cref="BreakKind.None"/>.
    /// </summary>
    Task<BreakKind> GetBreakKindAsync(
        TenantScope tenantScope, Guid leaveTypeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Həmin YERLİ gündə işçinin BAŞLATDIĞI fasilə sayı (<c>daily_break_usage.count_used</c>).
    /// <para>
    /// Hədd «gündə neçə dəfə BAŞLADI» sualına aiddir — gecə yarısını keçən fasilə
    /// BAŞLANĞIC gününə yazılır (SPEC <c>daily_break_usage.usage_date</c> şərhi).
    /// </para>
    /// </summary>
    Task<int> GetBreaksStartedAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly usageDate, BreakKind kind,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fasilə başlanğıcını sayğaca yazır (upsert, <c>count_used + 1</c>).
    /// <see cref="BreakKind.None"/> üçün heç nə etmir — adi icazə sayğaca düşmür.
    /// </summary>
    Task RecordBreakStartedAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly usageDate, BreakKind kind,
        DateTimeOffset startedAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Həmin ayda işçinin istifadə etdiyi icazə dəqiqələrinin CƏMİ
    /// (<c>leave_requests.total_minutes</c>, tamamlanmış sətirlər).
    ///
    /// <para>
    /// <b>Niyə il/ay DEYİL, mütləq aralıq:</b> əvvəl imza <c>(int year, int month)</c> idi
    /// və çağıran ay etiketini mağazanın YERLİ günündən çıxarırdı (Y-26), Infrastructure
    /// isə həmin etiketi UTC yarımgecəsinə çevirirdi. İki fərqli təqvim: Bakıda (UTC+4)
    /// ayın 1-i 00:00–04:00 arasındakı icazələr ÖNCƏKİ UTC ayına düşdüyü üçün nə köhnə,
    /// nə yeni aya sayılırdı — həmin saatlarda aylıq hədd faktiki olaraq işləmirdi.
    /// İndi «ay» anlayışının yeganə mənbəyi çağırandır (mağazanın qurşağı), port isə
    /// sadəcə verilmiş [start, end) UTC aralığını sorğulayır — qat sırası da pozulmur.
    /// </para>
    /// </summary>
    /// <param name="monthStartUtc">Ayın YERLİ başlanğıcının UTC qarşılığı (daxil).</param>
    /// <param name="monthEndUtc">Növbəti ayın YERLİ başlanğıcının UTC qarşılığı (xaric).</param>
    Task<int> GetMonthlyUsedMinutesAsync(
        TenantScope tenantScope, Guid employeeId,
        DateTimeOffset monthStartUtc, DateTimeOffset monthEndUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Filialın IANA saat qurşağı — bax <see cref="IStoreTimeZoneReader"/>.
    /// </summary>
    new Task<string?> GetStoreTimeZoneAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Filialın IANA saat qurşağı (<c>stores.timezone</c>).
///
/// <para>
/// <b>Niyə ayrıca port:</b> «mağazanın günü» sualı yalnız kvota sayğacına aid deyil — növbə
/// dəyişmə sorğusunun «bugün»ü də ondan asılıdır. <see cref="ILeaveQuotaReader"/>-in
/// bütövünü inject etmək həmin yerlərə lazımsız kvota metodlarını da gətirərdi; qurşağı
/// ayrı porta çıxarmaq isə mövcud implementasiyanı DƏYİŞMİR (o, bu üzvü onsuz da daşıyır).
/// </para>
/// <para>
/// Sütun <c>NOT NULL DEFAULT 'Asia/Baku'</c>-dur, ona görə boş qayıtma normal hal DEYİL —
/// çağıran onu xəta kimi qiymətləndirir.
/// </para>
/// </summary>
public interface IStoreTimeZoneReader
{
    Task<string?> GetStoreTimeZoneAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default);
}
