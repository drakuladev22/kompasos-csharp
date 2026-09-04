using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace KompasOS.Core.Domain.Erp;

/// <summary>
/// FAZA 6 / Y-44 — 1C-dən gələn BİR satış sənədi (Python <c>OneCSaleRecord</c> portu).
/// <para>
/// Bu, <c>sales_transactions</c> sətri DEYİL — o sətrə çevrilməzdən əvvəl işçi/mağaza
/// uyğunlaşdırmasından keçir. Burada yalnız 1C-nin dediyi var.
/// </para>
/// </summary>
/// <param name="DocumentId">
/// 1C sənəd nömrəsi. <b>İdempotentliyin açarıdır</b> — DB-də
/// <c>UNIQUE (server_id, one_c_document_id)</c> ilə qorunur, ona görə eyni sənədin iki dəfə
/// gəlməsi iki xal yazmır.
/// </param>
/// <param name="DocumentAt">
/// Sənədin 1C-dəki vaxtı (SERVER saatı). Qurşaq etiketi UTC qoyulur, lakin bu «vaxt UTC-dir»
/// demək DEYİL: müqayisə həmişə EYNİ serverin öz dəyərləri arasındadır, ona görə etiket
/// nəticəyə təsir etmir. Etiketsiz (naive) saxlamaq isə müqayisəni təhlükəli edərdi.
/// </param>
/// <param name="SellerCode">1C-dəki satıcı ID-si. Boş ola bilər — o zaman ad fallback-ı işləyir.</param>
/// <param name="SellerName">Satıcının 1C-dəki adı — YALNIZ fallback üçün.</param>
/// <param name="StoreCode">1C mağaza kodu. <c>store_server_mapping</c> ilə mağazaya bağlanır.</param>
/// <param name="GrossAmount">Satışın brüt məbləği.</param>
public sealed record OneCSaleRecord(
    string DocumentId,
    DateTimeOffset DocumentAt,
    string? SellerCode,
    string? SellerName,
    string StoreCode,
    decimal GrossAmount);

/// <summary>
/// FAZA 6 / Y-44 — bir serverin harada qaldığı (Python <c>SyncCursor</c> portu).
///
/// <para>
/// <b>Niyə <c>&gt;=</c> və sərhəd siyahısı, sadəcə <c>&gt;</c> deyil:</b> sənədlər vaxta görə
/// sıralanır. Kursor <c>&gt;</c> ilə irəniləsəydi, son sənədlə EYNİ saniyədə yazılmış digər
/// sənədlər həmişəlik atlanardı — pərakəndədə eyni saniyədə bir neçə çek adi haldır və
/// atlanan satış işçinin premiyasından İTƏRDİ. Ona görə sorğu <c>&gt;=</c> ilə gedir,
/// sərhəddəki sənədlərin ID-ləri isə burada saxlanılıb növbəti dövrdə süzülür: nə sənəd
/// atlanır, nə də təkrar emal olunur.
/// </para>
/// <para>
/// İkinci qoruma qatı DB-dədir: <c>UNIQUE (server_id, one_c_document_id)</c>.
/// </para>
/// </summary>
public sealed record SyncCursor
{
    public static readonly SyncCursor Initial = new();

    /// <summary>Emal edilmiş son sənədin vaxtı. <c>null</c> = ilk dövr.</summary>
    public DateTimeOffset? LastDocumentAt { get; init; }

    /// <summary>
    /// <see cref="LastDocumentAt"/> ilə EYNİ vaxta malik, artıq emal edilmiş sənədlər.
    /// Yalnız sərhəd saniyəsinə aiddir — ona görə kiçik qalır.
    /// </summary>
    public ImmutableHashSet<string> BoundaryDocumentIds { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>Diaqnostika — son dövrdə neçə sənəd gətirildi.</summary>
    public int LastBatchSize { get; init; }

    public bool IsInitial => LastDocumentAt is null;

    /// <summary>Sənəd sərhəd saniyəsində artıq emal olunubmu.</summary>
    public bool AlreadySeen(OneCSaleRecord record)
        => LastDocumentAt is not null
           && record.DocumentAt == LastDocumentAt
           && BoundaryDocumentIds.Contains(record.DocumentId);

    /// <summary>
    /// Emal edilmiş partiyaya görə yeni kursor.
    /// <para>
    /// <b>Boş partiya kursoru DƏYİŞMİR</b> — əks halda «yeni sənəd yoxdur» vəziyyəti kursoru
    /// irəli sürüb sonradan gələn gec-yazılmış sənədləri atlaya bilərdi.
    /// </para>
    /// </summary>
    public SyncCursor Advanced(IReadOnlyList<OneCSaleRecord> batch)
    {
        if (batch is null) throw new ArgumentNullException(nameof(batch));
        if (batch.Count == 0) return this with { LastBatchSize = 0 };

        var newest = batch.Max(r => r.DocumentAt);
        var boundary = batch.Where(r => r.DocumentAt == newest)
                            .Select(r => r.DocumentId)
                            .ToImmutableHashSet();

        // Eyni sərhəd saniyəsində qaldıqsa əvvəlki ID-lər UNUDULMAMALIDIR — yoxsa həmin
        // saniyədəki köhnə sənədlər növbəti dövrdə «yeni» kimi qayıdardı.
        if (newest == LastDocumentAt)
            boundary = boundary.Union(BoundaryDocumentIds);

        return new SyncCursor
        {
            LastDocumentAt = newest,
            BoundaryDocumentIds = boundary,
            LastBatchSize = batch.Count,
        };
    }

    /// <summary>Kursordan sonrakı YENİ sənədləri süzür (sərhəd saniyəsi təkrarı atılır).</summary>
    public IReadOnlyList<OneCSaleRecord> NewRecords(IEnumerable<OneCSaleRecord> records)
        => records.Where(r => !AlreadySeen(r)).ToList();
}

/// <summary>
/// 1C cavabının FORMASI gözlənilməzdir (məbləğ rəqəm deyil, tarix oxunmur, sahə yoxdur).
/// <para>
/// Şəbəkə/autentifikasiya xətalarından AYRILIR: onlar təkrar cəhdlə keçə bilər, bu isə
/// keçməz — konfiqurasiya və ya 1C tərəfindəki sənəd sxemi düzəlməlidir.
/// </para>
/// </summary>
public sealed class ErpProtocolException : Exception
{
    public ErpProtocolException(string message, string? documentId = null, string? value = null)
        : base(message)
    {
        DocumentId = documentId;
        Value = value;
    }

    public string? DocumentId { get; }
    public string? Value { get; }
}

/// <summary>
/// FAZA 6 / Y-44 — 1C-nin mətn sahələrinin oxunması (Python <c>connector_base</c> portu).
/// <para>
/// Üç konnektorda EYNİ olmalıdır: bir nüsxə düzəldilib digəri arxada qalsaydı, HTTP-də
/// düzgün oxunan məbləğ CSV-də sıfır kimi düşərdi və satış xalı səssizcə itərdi.
/// </para>
/// </summary>
public static class OneCFieldReader
{
    /// <summary>
    /// Satış məbləğini oxuyur.
    /// <para>
    /// <b>ONDALIQ VERGÜL QƏSDƏN QƏBUL EDİLİR:</b> 1C-nin CSV ixracı regional parametrlərə görə
    /// «1 234,56» yaza bilər. Rədd etsəydik, tam düzgün ixrac faylı «məbləğ rəqəm deyil»
    /// xətası ilə dayanardı.
    /// </para>
    /// <list type="bullet">
    ///   <item><c>"1 234,56"</c> → 1234.56 (boşluq minlik, vergül onluq)</item>
    ///   <item><c>"1,234.56"</c> → 1234.56 (hər ikisi varsa vergül MİNLİKdir)</item>
    ///   <item><c>"1234,56"</c> → 1234.56</item>
    /// </list>
    /// </summary>
    public static decimal ToDecimal(string? raw, string documentId)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;

        // Birinci əvəzləmə BÖLÜNMƏYƏN boşluğu (U+00A0) atır: Excel və 1C ixracı minlik
        // ayırıcısı kimi məhz onu yazır və adi boşluq süzgəci onu TUTMUR.
        var text = raw.Trim().Replace(" ", string.Empty, StringComparison.Ordinal)
                             .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (text.Contains(',', StringComparison.Ordinal))
        {
            text = text.Contains('.', StringComparison.Ordinal)
                ? text.Replace(",", string.Empty, StringComparison.Ordinal)   // vergül = minlik
                : text.Replace(',', '.');                                     // vergül = onluq
        }

        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            throw new ErpProtocolException(
                "Satış məbləği rəqəm deyil.", documentId, Truncate(raw));

        return value;
    }

    /// <summary>
    /// 1C sənəd vaxtını oxuyur.
    /// <para>
    /// 1C tarixləri qurşaq məlumatı OLMADAN qaytarır (server saatı). Etiketsiz saxlamaq
    /// müqayisəni təhlükəli edərdi, ona görə dəyər UTC etiketi ilə daşınır — bu, «vaxt
    /// UTC-dir» demək deyil (bax <see cref="OneCSaleRecord.DocumentAt"/>).
    /// </para>
    /// <para>
    /// <paramref name="formats"/> YALNIZ fayl mübadiləsi üçündür: CSV-də tarix
    /// «14.08.2026 19:30» kimi yerli formatda ola bilər və ISO parseri onu oxumur. Şablon
    /// sihirbazdan gəlir, koda BƏRK-YAZILMIR.
    /// </para>
    /// </summary>
    public static DateTimeOffset ToDateTime(
        string? raw, string documentId, IReadOnlyList<string>? formats = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new ErpProtocolException("1C sənədində tarix yoxdur.", documentId);

        var text = raw.Trim();

        if (formats is not null)
        {
            foreach (var pattern in formats)
            {
                if (DateTime.TryParseExact(text, pattern, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var exact))
                    return new DateTimeOffset(DateTime.SpecifyKind(exact, DateTimeKind.Utc));
            }
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed;

        throw new ErpProtocolException("1C sənədinin tarixi oxunmadı.", documentId, Truncate(raw));
    }

    /// <summary>İSTƏYƏ BAĞLI mətn — boş dəyər <c>null</c> olur, boş sətir yox.</summary>
    public static string? OptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>MƏCBURİ mətn — yoxdursa protokol xətası (sükutla boş sətir DEYİL).</summary>
    public static string RequiredText(string? value, string fieldName, string documentId)
        => string.IsNullOrWhiteSpace(value)
            ? throw new ErpProtocolException($"1C sənədində «{fieldName}» sahəsi boşdur.", documentId)
            : value.Trim();

    private static string Truncate(string value)
        => value.Length <= 50 ? value : value[..50];
}
