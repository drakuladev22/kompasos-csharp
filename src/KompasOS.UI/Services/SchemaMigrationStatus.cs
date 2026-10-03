using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Bazada tətbiq olunmamış miqrasiyalar — Root-un shell zolağının mənbəyi.
///
/// <para>
/// <b>NİYƏ VAR (2026-10-03).</b> Yeniləmə (Setup.exe və ya avtomatik yeniləmə) yeni SQL faylını
/// <c>migrations\</c> qovluğuna qoyur, bazaya isə tətbiq ETMİR — bu, Root-un açıq addımıdır.
/// Addım unudulanda proqram heç nə demirdi: 027 tətbiq olunmayanda flag-lər bazada yox idi və
/// CEO da daxil heç kim üç yeni ekranı görmürdü, səbəb isə heç yerdə yazılmırdı.
/// </para>
///
/// <para>
/// <b>Niyə bildiriş (<c>notifications</c> sətri) deyil, canlı vəziyyət:</b> miqrasiya BAZAYA
/// aiddir, bildiriş isə bir şirkətə bağlıdır — bir bazada bir neçə şirkət ola bilər. Üstəlik
/// bildiriş tətbiqdən sonra da «gözləyir» deyə qalardı; bu vəziyyət isə tətbiq olunan kimi
/// yenilənir və zolaq öz-özünə yox olur.
/// </para>
///
/// <para>
/// <b>Naməlum vəziyyət xəbərdarlıq nə yaradır, nə silir.</b> Yoxlama sınsa (şəbəkə, DSN) əvvəlki
/// nəticə qalır və səbəb jurnala yazılır. Boş siyahı «hər şey tətbiq olunub» deməkdir —
/// «yoxlana bilmədi» yox; yalançı zolaq Root-u boş yerə bazaya DDL göndərməyə yönəldərdi.
/// </para>
/// </summary>
public interface ISchemaMigrationStatus
{
    /// <summary>Son uğurlu yoxlamada tətbiq olunmamış fayllar, tətbiq sırası ilə.</summary>
    IReadOnlyList<string> Pending { get; }

    /// <summary><see cref="Pending"/> dəyişəndə — fon axınından gələ bilər.</summary>
    event EventHandler? Changed;

    /// <summary>Qovluğu reyestrlə yenidən müqayisə edir. İstisna atmır (ləğvdən başqa).</summary>
    Task RefreshAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="ISchemaMigrationStatus"/>
public sealed class SchemaMigrationStatus : ISchemaMigrationStatus
{
    private readonly SqlMigrationRunner _runner;
    private readonly string _migrationsDirectory;
    private readonly ILogger<SchemaMigrationStatus> _log;
    private readonly object _lock = new();
    private IReadOnlyList<string> _pending = Array.Empty<string>();

    /// <param name="migrationsDirectory">
    /// Root panelinin düyməsinin işlətdiyi qovluqla EYNİ olmalıdır (<c>.exe</c>-nin yanındakı
    /// <c>migrations\</c>) — zolaq bir qovluğa, düymə başqasına baxsaydı «gözləyir» deyib heç
    /// nə tətbiq etməzdi.
    /// </param>
    public SchemaMigrationStatus(
        SqlMigrationRunner runner, string migrationsDirectory, ILogger<SchemaMigrationStatus> log)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _migrationsDirectory = migrationsDirectory ?? throw new ArgumentNullException(nameof(migrationsDirectory));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public IReadOnlyList<string> Pending { get { lock (_lock) return _pending; } }

    public event EventHandler? Changed;

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        // Qovluq yoxdursa (paketsiz dev qaçışı) müqayisə ediləcək heç nə yoxdur — bu, xəta
        // deyil, «bu quraşdırma miqrasiya daşımır» halıdır.
        if (!Directory.Exists(_migrationsDirectory)) return;

        IReadOnlyList<string> pending;
        try
        {
            pending = await _runner.GetPendingAsync(_migrationsDirectory, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "MIGRATION_STATUS_CHECK_FAILED — əvvəlki nəticə saxlanılır.");
            return;
        }

        lock (_lock)
        {
            if (_pending.SequenceEqual(pending, StringComparer.OrdinalIgnoreCase)) return;
            _pending = pending;
        }

        if (pending.Count > 0)
            _log.LogWarning("MIGRATION_PENDING count={Count} files={Files}", pending.Count, string.Join(", ", pending));

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
