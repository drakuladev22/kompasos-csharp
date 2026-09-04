using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 6 — İKİ AYRI aylıq `.xlsx` faylı. Python
/// <c>src/infrastructure/reporting/excel.py::ExcelReportWriter</c> köçürməsi.
///
/// <para>
/// <b>NİYƏ «HƏR İKİSİNİ YAZ» METODU YOXDUR:</b> Python-dakı ilə eyni səbəb — bölmə 6
/// iki faylın «ayrı məqsədə xidmət etdiyini və QARIŞDIRILMAMALI olduğunu» tələb edir.
/// Bir metod hər iki vərəqi eyni iş kitabına yazsaydı, mühasib cərimə sütununu maaş
/// cədvəlinin yanında görərdi — məhz spesifikasiyanın bağladığı səhv.
/// </para>
///
/// <para>
/// <b>NİYƏ <c>byte[]</c>, <c>Path</c> YOX (Python-dan FƏRQ):</b> C# tərəfdə eyni bayt
/// massivi həm diskə yazılır, həm Google Drive-a yüklənir, həm də e-poçta qoşulur.
/// Yazıcı faylı özü saxlasaydı, Drive yolu onu diskdən TƏKRAR oxumalı olardı və
/// «diskdəki fayl ilə göndərilən fayl fərqlidir» sinifli səhv mümkün olardı.
/// Fayl ADI isə burada qalır — o, hesabatın müqaviləsinin bir hissəsidir.
/// </para>
///
/// <para>
/// <b>MƏBLƏĞ XANASI ƏDƏDDİR, MƏTN YOX:</b> mühasib faylda <c>SUM()</c> çıxarır.
/// «12.50 AZN» mətni olsaydı <c>SUM()</c> sükutla sıfır qaytarardı. «AZN» format
/// maskasındadır (<c>#,##0.00" AZN"</c>).
/// </para>
/// </summary>
public interface IMonthlyReportWriter
{
    /// <summary>FAYL 1 — Aylıq Davamiyyət. Cərimə məlumatı BU FAYLDA YOXDUR.</summary>
    /// <param name="notes">İşçi → əl ilə edilmiş düzəlişin qeydi. Mənbəyi audit-li
    /// düzəliş axınıdır; ayrıca «sərbəst qeyd» sahəsi QƏSDƏN yoxdur (Python modul
    /// başlığı: audit-siz ikinci mətn kanalı «düzəldilib, amma niyə bilinmir» halını
    /// geri gətirərdi). <c>null</c> → sütun var, xanalar boş.</param>
    Task<byte[]> WriteAttendanceAsync(
        IReadOnlyList<MonthlyAttendanceRow> rows,
        ReportRange period,
        IReadOnlyDictionary<Guid, string>? notes = null,
        CancellationToken ct = default);

    /// <summary>FAYL 2 — Premiya və Cərimə. Cərimələr ƏSAS MAAŞDAN DEYİL, PREMİYADAN tutulur.</summary>
    Task<byte[]> WriteBonusPenaltyAsync(
        BonusPenaltySelection selection,
        ReportRange period,
        IReadOnlyDictionary<Guid, string>? notes = null,
        CancellationToken ct = default);

    /// <summary>«Davamiyyet_2026-08.xlsx» — bax <see cref="BonusPenaltyFileName"/>.</summary>
    string AttendanceFileName(ReportRange period);

    /// <summary>
    /// «Premiya_Cerime_2026-08.xlsx». Fayl adı LATIN hərfləri ilədir, faylın DAXİLİ isə
    /// tam Azərbaycan dilindədir: ad Windows / e-poçt / 1C arasında gəzir və <c>ə/ı/ş</c>
    /// bəzi köhnə sistemlərdə pozulur (Python <c>excel.py</c> modul başlığı).
    /// Dövr açarı adda saxlanılır ki, iki fərqli ayın faylı eyni qovluqda qarışmasın.
    /// </summary>
    string BonusPenaltyFileName(ReportRange period);
}
