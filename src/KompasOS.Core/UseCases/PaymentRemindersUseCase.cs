using KompasOS.Core.Domain.Policies;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Reminders;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8 — ödəniş xatırlatmaları (Python <c>payment_reminders.py</c> köçürməsi).
/// <para>
/// <b>NİYƏ İCAZƏ YOXLAMASI YOXDUR:</b> planlayıcı çağırır, aktor deyil. Master Lisenziya Paneli
/// bütün müştəriləri bir siyahıda görür (per-tenant kontekstdən kənarda) — yeganə çağıran nöqtəsi
/// planlaşdırılmış işdir (bax Python modul başlığı, «run gündə bir dəfə»).
/// </para>
/// <para>
/// <b>QISMƏN UĞURSUZLUĞA DÖZÜMLÜLÜK:</b> bir müştəriyə göndərmə uğursuz olarsa QALANLARI DAVAM EDİR.
/// Uğursuz olan mərhələ <see cref="ISentReminderLog.MarkSentAsync"/> ALMIR — növbəti dövrdə
/// yenidən cəhd edilir.
/// </para>
/// </summary>
public sealed class PaymentRemindersUseCase
{
    /// <summary>Xatırlatma cədvəlinin fallback-ı — mənfi = ƏVVƏL, müsbət = SONRA (bax Python modul başlığı).</summary>
    public static readonly IReadOnlyList<int> DefaultOffsetDays = new[] { -7, -3, -1, 1, 7 };

    private readonly IReminderSender _sender;
    private readonly ISentReminderLog _log;
    private readonly IReadOnlyList<int> _offsets;

    private readonly ISystemLimits? _limits;

    /// <param name="limits">
    /// <c>LICENSE_PAYMENT_REMINDER_OFFSET_DAYS</c> mənbəyi. Açar DB-də CSV kimi saxlanılır
    /// (<c>-7,-3,-1,1,7</c>) — həm ödənişdən ƏVVƏLKİ, həm SONRAKI günlər.
    /// </param>
    public PaymentRemindersUseCase(
        IReminderSender sender, ISentReminderLog log,
        IReadOnlyList<int>? offsetDays = null, ISystemLimits? limits = null)
    {
        _sender = sender; _log = log; _limits = limits;
        _offsets = offsetDays ?? DefaultOffsetDays;
        _offsetsPinned = offsetDays is not null;
    }

    private readonly bool _offsetsPinned;

    /// <summary>
    /// Xatırlatma cədvəlini <c>system_limits</c>-dən oxuyur (#84).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> açar (<c>LICENSE_PAYMENT_REMINDER_OFFSET_DAYS</c>) elan olunub,
    /// defoltu var, LAKİN heç kim oxumurdu — konstruktora dəyər ötürən çağıran da yox idi.
    /// Yəni sahibkar «müştəriyə 14 gün əvvəl xəbər ver» deyə bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Parse edilə bilməyən dəyər SÜKUTLA boş cədvələ çevrilmir</b> — boş cədvəl heç bir
    /// xatırlatma göndərilməməsi demək olardı və bu, səssiz gəlir itkisidir. Səhv formatda
    /// defolt tətbiq olunur.
    /// </para>
    /// </summary>
    /// <remarks>
    /// <b>Niyə <c>public</c>:</b> ödənişlər ekranı EYNİ cədvəli göstərir. Ekran öz
    /// parse-ını yazsaydı, iki fərqli oxu yaranardı və istifadəçi «-7,x,3» kimi qismən
    /// səhv dəyərdə ekranda bir cədvəl, planlayıcıda BAŞQA cədvəl görərdi.
    /// </remarks>
    public static IReadOnlyList<int> ParseOffsets(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultOffsetDays;

        var parsed = new List<int>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part.Trim(), System.Globalization.NumberStyles.Integer,
                             System.Globalization.CultureInfo.InvariantCulture, out var v))
            {
                // 0 mənasızdır (ödəniş günü ayrıca hal deyil) və 365-dən uzağı da.
                if (v != 0 && Math.Abs(v) <= 365) parsed.Add(v);
            }
        }

        return parsed.Count > 0 ? parsed : DefaultOffsetDays;
    }

    public async Task<ReminderRun> RunAsync(
        IEnumerable<TenantBilling> tenants, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var run = new ReminderRun();

        // #84 — cədvəl HƏR İCRADA yenidən oxunur: sahibkar Root paneldən dəyişən kimi
        // növbəti tur yeni cədvəllə getməlidir. Açıq ötürülübsə (test) toxunulmur.
        var offsets = _offsets;
        if (!_offsetsPinned && _limits is not null)
        {
            try
            {
                var raw = await _limits
                    .GetStringAsync(TenantScope.Root, SystemLimitKey.LicensePaymentReminderOffsetDays, ct)
                    .ConfigureAwait(false);
                offsets = ParseOffsets(raw);
            }
            catch (Exception)
            {
                // Limit oxunmadısa xatırlatmalar DAYANMIR — defolt cədvəl işləyir.
                offsets = DefaultOffsetDays;
            }
        }

        foreach (var billing in tenants)
        {
            var message = BuildMessage(billing, today, offsets);
            if (message is null) continue;

            if (await _log.WasSentAsync(TenantScope.Root, message.StageKey, ct).ConfigureAwait(false))
            {
                run.SkippedAlreadySent++;
                continue;
            }

            try
            {
                await _sender.SendAsync(message, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Bir müştəriyə uğursuz göndəriş digərlərini xəbərsiz qoymamalıdır.
                // Uğursuz mərhələ `mark_sent` almır → növbəti dövrdə yenidən cəhd.
                run.Failed.Add(message.TenantId);
                continue;
            }

            await _log.MarkSentAsync(TenantScope.Root, message.StageKey, now, ct).ConfigureAwait(false);
            run.Sent.Add(message);
        }

        return run;
    }

    /// <summary>Bugün bu müştəriyə xatırlatma düşürmü — <c>null</c> = bugün onun üçün mərhələ yoxdur.</summary>
    public static ReminderMessage? BuildMessage(TenantBilling billing, DateOnly today, IReadOnlyList<int>? offsetDays = null)
    {
        var offsets = offsetDays ?? DefaultOffsetDays;
        var daysLeft = billing.DaysUntilExpiry(today);
        if (daysLeft is null) return null;

        // daysLeft müsbətdirsə bitməyə var; offset isə mənfi işarə ilə yazılıb.
        var offset = -daysLeft.Value;
        var found = false;
        foreach (var o in offsets) if (o == offset) { found = true; break; }
        if (!found) return null;

        var (title, body) = offset < 0
            ? ("Lisenziya müddəti yaxınlaşır",
                $"«{billing.TenantName}» lisenziyasının müddəti {Math.Abs(offset)} gün sonra ({billing.ExpiresOn:dd.MM.yyyy}) bitir. Fasiləsiz iş üçün ödənişi vaxtında tamamlayın.")
            : ("Lisenziya müddəti bitib",
                $"«{billing.TenantName}» lisenziyasının müddəti {offset} gün əvvəl ({billing.ExpiresOn:dd.MM.yyyy}) bitib. Ödəniş edilməzsə giriş məhdudlaşdırılacaq.");

        return new ReminderMessage(billing.TenantId, billing.TenantName, billing.ContactEmail, offset, title, body);
    }
}

public sealed class ReminderRun
{
    public List<ReminderMessage> Sent { get; } = new();
    public int SkippedAlreadySent { get; set; }
    public List<string> Failed { get; } = new();
    public int SentCount => Sent.Count;
}

/// <summary>Göndərilmiş xatırlatma qeydi.
/// <remarks>Wave 10 B: <c>stage_key</c> lokal olaraq tenant-in adını daşıyır, amma sxema
/// səviyyəsində UNIQUE per tenant — TenantScope overload lazımdır ki, vendor cross-tenant
/// (Root) planlayıcısı ilə tenant-scoped test-lər eyni portu bölüşə bilsin.</remarks></summary>
public interface ISentReminderLog
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> WasSentAsync(string stageKey, CancellationToken ct = default);
    Task<bool> WasSentAsync(TenantScope tenantScope, string stageKey, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return WasSentAsync(stageKey, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task MarkSentAsync(string stageKey, DateTimeOffset sentAt, CancellationToken ct = default);
    Task MarkSentAsync(TenantScope tenantScope, string stageKey, DateTimeOffset sentAt, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return MarkSentAsync(stageKey, sentAt, ct);
#pragma warning restore CS0618
    }
}

public interface IReminderSender
{
    Task SendAsync(ReminderMessage message, CancellationToken ct = default);
}
