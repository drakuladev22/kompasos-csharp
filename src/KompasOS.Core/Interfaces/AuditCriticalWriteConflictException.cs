using System;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FAZA 6 / K-04 — audit-kritik sətrin YEKUN vəziyyəti üzərinə yazmaq cəhdi rədd edildi.
///
/// <para>
/// <b>Niyə ayrıca tip var:</b> CLAUDE.md audit-kritik cədvəllər (<c>leave_requests</c>,
/// <c>fines</c>, <c>audit_logs</c>) üçün last-write-wins-i qadağan edir — konflikt
/// «birləşdirilmir», ÜZƏ ÇIXARILIR. Repozitoriya qatı <c>ON CONFLICT … DO UPDATE … WHERE</c>
/// qapısı ilə yazını bloklayır; Postgres bu halda istisna ATMIR, sadəcə <c>0</c> təsirlənmiş
/// sətir qaytarır. Nəticə yoxlanılmasaydı çağıran «uğur» görərdi və qərar sükutla itərdi.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="InvalidOperationException"/>-dan TÖRƏMİR:</b> use case-lər domen qaydası
/// pozuntusunu (<c>InvalidOperationException</c>/<c>DomainRuleException</c>) tutub istifadəçiyə
/// «bu əməliyyat mümkün deyil» kimi göstərir. Konkurrensiya konflikti isə FƏRQLİ hadisədir —
/// aktorun səhvi deyil, İKİNCİ aktorun eyni sətri artıq yekunlaşdırmasıdır və cavab «yenidən
/// oxu, sonra qərar ver»dir. Eyni iyerarxiyaya salsaydıq mövcud <c>catch</c> blokları onu
/// sükutla adi domen xətasına çevirərdi — yəni qapını qoyub üzə çıxarmağı yenidən itirərdik.
/// </para>
/// </summary>
public sealed class AuditCriticalWriteConflictException : Exception
{
    public AuditCriticalWriteConflictException(string table, Guid rowId, string message, Exception? inner = null)
        : base(message, inner)
    {
        Table = table;
        RowId = rowId;
    }

    /// <summary>Sxemlə birlikdə tam cədvəl adı (məs. <c>kompasos.fines</c>) — log korrelyasiyası üçün.</summary>
    public string Table { get; }

    /// <summary>Yazıla bilməyən sətrin identifikatoru.</summary>
    public Guid RowId { get; }
}
