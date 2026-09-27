using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Interfaces;

namespace KompasOS.UI.Services;

/// <summary>
/// Zəngin sayğac tikində «YENİ bildiriş gəldimi» qərarı — səs yalnız bu halda çalınır.
///
/// <para>
/// <b>Niyə sayğacın artması deyil, ID dəsti:</b> istifadəçi qutunu açanda sayğac sıfırlanır,
/// iki tik arasında isə bir bildiriş oxunub başqası gələ bilər — say eyni qalar, səs isə
/// çalınmazdı. ID dəsti «əvvəl görmədiyim oxunmamış sətir» sualına birbaşa cavab verir.
/// </para>
///
/// <para>
/// <b>Girişdən sonrakı İLK tik səssizdir</b> (baza xətti): əks halda hər proqram açılışında
/// köhnə oxunmamış bildirişlər üçün səs çalınardı — istifadəçi səsi «yeni bir şey var» kimi
/// oxuyur, köhnəni ona xatırlatmaq səsi mənasızlaşdırardı. Köhnə bildirişlər sayğacda görünür.
/// </para>
///
/// <para>
/// Yayım sətirləri (<see cref="InboxNotification.IsBroadcast"/>) sayılmır — onlar heç vaxt
/// «oxundu» olmur, sayğacda da iştirak etmir.
/// </para>
/// </summary>
public sealed class NewNotificationDetector
{
    private HashSet<Guid>? _knownUnread;

    /// <summary>Aktor dəyişdi (giriş/çıxış) — növbəti müşahidə yeni baza xəttidir.</summary>
    public void Reset() => _knownUnread = null;

    /// <returns>Əvvəlki müşahidədə olmayan oxunmamış şəxsi bildiriş varsa <c>true</c>.</returns>
    public bool Observe(IEnumerable<InboxNotification> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var unread = rows.Where(r => r.IsUnread && !r.IsBroadcast).Select(r => r.Id).ToHashSet();
        var baseline = _knownUnread;
        _knownUnread = unread;
        return baseline is not null && unread.Any(id => !baseline.Contains(id));
    }
}
