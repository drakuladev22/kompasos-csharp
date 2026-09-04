using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Integrations;

/// <summary>
/// FAZA 6 / Y-44 — satış sənədinin 1C-dəki adları (<c>erp_servers.document_mapping_json</c>).
///
/// <para>
/// <b>Niyə koda bərk-yazılmır:</b> OData-nın özü standartdır, lakin sənəd və rekvizit adları
/// 1C KONFİQURASİYASINDAN asılıdır («Розница», «Управление Торговлей», fərdi bazalar).
/// Müştəri bir neçə brendlə işləyir və hər birinin öz bazası ola bilər — adları koda
/// yazsaydıq, hər yeni baza üçün müştəri BİZƏ müraciət etməli olardı.
/// </para>
/// <para>
/// <c>Ref_Key</c> və <c>Date</c> İSTİSNADIR: onlar 1C OData-nın PLATFORMA səviyyəli
/// sahələridir və konfiqurasiyadan asılı deyil.
/// </para>
/// </summary>
/// <param name="SellerNameField">
/// İSTƏYƏ BAĞLI — yalnız ad-əsaslı fallback uyğunlaşması üçün. <c>null</c> olanda fallback
/// işləmir və uyğunlaşmayan sətir birbaşa «Təyin olunmayıb» növbəsinə düşür.
/// </param>
/// <param name="DateFormats">
/// YALNIZ fayl mübadiləsi üçün: CSV-də tarix «14.08.2026 19:30» kimi yerli formatda ola
/// bilər və ISO parseri onu oxumur. Şablon sihirbazdan gəlir.
/// </param>
public sealed record OneCDocumentMapping(
    string EntityName = "Document_RealizaciyaTovarovUslug",
    string SellerField = "Otvetstvennyj_Key",
    string StoreField = "Sklad_Key",
    string AmountField = "SummaDokumenta",
    string? SellerNameField = "Otvetstvennyj",
    string DocumentIdField = "Ref_Key",
    string DateField = "Date",
    IReadOnlyList<string>? DateFormats = null)
{
    public static readonly OneCDocumentMapping Default = new();

    /// <summary>OData <c>$select</c> siyahısı — lazımsız rekvizitlər şəbəkəyə düşməsin.</summary>
    public string SelectedFields()
    {
        var names = new List<string> { DocumentIdField, DateField, SellerField, StoreField, AmountField };
        if (!string.IsNullOrWhiteSpace(SellerNameField)) names.Add(SellerNameField!);
        return string.Join(',', names.Distinct(StringComparer.Ordinal));
    }
}
