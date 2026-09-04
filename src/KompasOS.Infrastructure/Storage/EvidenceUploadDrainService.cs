using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Sübut yükləmə növbəsini arxa fonda boşaldan hosted servis.
///
/// <para>
/// <b>Aktiv tenant-i necə tapır:</b> servis proses başlayanda — yəni HƏLƏ LOGIN OLMAMIŞ —
/// işə düşür, ona görə tenant-i konstruktorda ala BİLMƏZ. Hər dövrədə
/// <see cref="IDriveScopeFactory.CreateForCurrentTenant"/> çağırılır; o, <c>null</c>
/// qaytararsa dövrə ötürülür. Login olunanda növbəti dövrə (ən çoxu 1 dəqiqə sonra) qrafı
/// qurur — ayrıca «login hadisəsinə abunə ol» mexanizmi lazım deyil və o, UI-a asılılıq
/// yaradardı.
/// </para>
///
/// <para>
/// <b>Sükutla DAYANMIR:</b> tenant yoxdursa səbəb (<see cref="IAmbientTenantContext.UnavailableReasonAz"/>)
/// jurnala yazılır. Lakin HƏR dəqiqə eyni sətir jurnalı oxunmaz edərdi, ona görə mesaj yalnız
/// SƏBƏB DƏYİŞƏNDƏ və ya <see cref="IdleLogInterval"/> keçəndə təkrarlanır — «alarm yorğunluğu»
/// ilə «sükutlu dayanma» arasındakı orta yol.
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> «fire-and-forget» tapşırıq YOXDUR. Hər dövrə <c>await</c> edilir və
/// hər istisna tutulub loglanır — udulmuş istisna ilə ölən fon sapı Python versiyasının
/// sükutlu dayanmalarının səbəb sinfi idi.
/// </para>
/// </summary>
public sealed class EvidenceUploadDrainService : BackgroundService
{
    private readonly IDriveScopeFactory _scopes;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<EvidenceUploadDrainService> _log;

    /// <summary>Turlar arası gözləmə. Növbənin ÖZ backoff cədvəli (30s → 2dq → 10dq) elementin
    /// nə vaxt yenidən cəhd ediləcəyini idarə edir; bu interval sadəcə «nə tez-tez baxaq»dır.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>İlk turdan əvvəl gözləmə — açılışda DI/config qurulmasını gözləyirik.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    /// <summary>Eyni «tenant yoxdur» səbəbinin jurnalda təkrarlanma tezliyi.</summary>
    internal static readonly TimeSpan IdleLogInterval = TimeSpan.FromMinutes(30);

    private string? _lastIdleReason;
    private DateTimeOffset _lastIdleLogUtc = DateTimeOffset.MinValue;

    public EvidenceUploadDrainService(
        IDriveScopeFactory scopes,
        IAmbientTenantContext ambient,
        ILogger<EvidenceUploadDrainService> log)
    {
        _scopes = scopes;
        _ambient = ambient;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DrainOnceAsync(DateTimeOffset.UtcNow, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Bir turun uğursuzluğu servisi DAYANDIRMAMALIDIR — növbəti turda təkrar cəhd.
                _log.LogError(ex, "EVIDENCE_DRAIN_CYCLE_FAILED — növbəti turda təkrar cəhd ediləcək.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bir drain turu. Test/diaqnostika üçün ayrıca çağırıla bilər.
    /// <c>null</c> = aktiv tenant yoxdur (dövrə ötürüldü, səbəb loglandı).
    /// </summary>
    public async Task<UploadRunReport?> DrainOnceAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var scope = _scopes.CreateForCurrentTenant();
        if (scope is null)
        {
            LogIdle(_ambient.UnavailableReasonAz, nowUtc);
            return null;
        }

        // Aktiv tenant qayıtdı — növbəti dayanma yenidən loglansın.
        _lastIdleReason = null;

        var report = await scope.RunUploadCycleAsync(nowUtc, ct).ConfigureAwait(false);
        LogProblems(report);
        return report;
    }

    private void LogIdle(string reason, DateTimeOffset nowUtc)
    {
        var reasonChanged = !string.Equals(_lastIdleReason, reason, StringComparison.Ordinal);
        if (!reasonChanged && nowUtc - _lastIdleLogUtc < IdleLogInterval) return;

        _lastIdleReason = reason;
        _lastIdleLogUtc = nowUtc;
        _log.LogInformation(
            "EVIDENCE_DRAIN_IDLE reason={Reason} impact=sübut-şəkilləri-lokal-növbədə-gözləyir-İTMİR",
            reason);
    }

    /// <summary>
    /// Uğursuzluqları AYRICA jurnal sətri kimi çıxarır. Hesabat obyektini sükutla atmaq
    /// «yükləmə işləyir» illüziyası yaradardı — halbuki <c>rejected</c> və
    /// <c>links_pending</c> məhz operator müdaxiləsi tələb edən vəziyyətlərdir.
    /// </summary>
    private void LogProblems(UploadRunReport report)
    {
        if (report.SkippedNoConnection)
            _log.LogWarning("EVIDENCE_DRAIN_SKIPPED reason=aktiv-Drive-bağlantısı-yoxdur");

        if (report.Rejected > 0)
            _log.LogError(
                "EVIDENCE_DRAIN_REJECTED count={Count} impact=bu-fayllar-təkrar-cəhd-EDİLMİR-operator-baxmalıdır",
                report.Rejected);

        if (report.LinksPending > 0)
            _log.LogError(
                "EVIDENCE_DRAIN_LINKS_PENDING count={Count} impact=şəkil-Drive-da-sahib-sətri-hələ-sübutsuz",
                report.LinksPending);

        foreach (var error in report.Errors)
            _log.LogWarning("EVIDENCE_DRAIN_ITEM_ERROR detail={Detail}", error);
    }
}
