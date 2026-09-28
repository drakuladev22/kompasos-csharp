using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace KompasOS.UI.Diagnostics;

/// <summary>
/// EHTİYAT NÜSXƏ — real bazada, real faylla, QA şirkətində (<c>KOMPASOS_SCENARIO_PART=backup</c>).
///
/// <para>
/// <b>Niyə ayrıca ssenari:</b> vahid testlər mühərriki saxta portlarla sınayır, lakin «nüsxə
/// HƏQİQƏTƏN alınırmı» sualının cavabı yalnız canlı bazadadır: 100-dən çox cədvəlin
/// <c>COPY</c> ixracı, RLS, advisory lock, fayl sistemi, gecə işçisinin qərarı və bildiriş.
/// Ekranın istifadə etdiyi <see cref="BackupAccessUseCase"/> çağırılır — yəni yoxlanan yol
/// istifadəçinin yolu ilə eynidir, yalnız dialoqlar yoxdur.
/// </para>
///
/// <para>
/// <b>Ayrı şirkət məcburidir.</b> Quraşdırma qalıcıdır (qovluq + bərpa şifrəsi) və gecə işçisi
/// bundan sonra həmin şirkətin nüsxəsini alacaq — müştəri şirkətində bunu sınamaq onun
/// ehtiyat nüsxə qərarını əvəzinə vermək olardı.
/// </para>
///
/// <para>
/// <b>Təkrar qaçış:</b> quraşdırma artıq varsa ilk-gün addımları (qısa şifrə, ilk quraşdırma,
/// «heç vaxt nüsxə olmayıb» bildirişi) atlanır və hesabatda səbəbi ilə görünür. Şifrə
/// dəyişmə addımı sonda şifrəni İLKİN dəyərinə qaytarır ki, növbəti qaçış eyni şifrə ilə işləsin.
/// </para>
/// </summary>
public sealed class BackupScenario
{
    private const string RoleLabel = "CEO";
    private const string Area = "Ehtiyat nüsxə";

    /// <summary>
    /// Heç vaxt mövcud olmayan şəbəkə qovluğu — yoxlama <c>ProbeTimeout</c> (10 s) ilə
    /// dayanmalıdır, ekranı donmamalıdır.
    /// </summary>
    private const string UnreachableFolder = @"\\kompasos-qa-yoxdur\nusxe";

    /// <summary>Nüsxə yaratma/yoxlama — ixrac + şifrələmə + oxuyub yoxlama; adi 10 s həddi yetmir.</summary>
    private static readonly TimeSpan LongStep = TimeSpan.FromMinutes(10);

    /// <summary>Əlçatmaz qovluq yoxlaması (10 s) + açar yaratma (Argon2id 64 MiB) üçün ehtiyat.</summary>
    private static readonly TimeSpan ProbeStep = TimeSpan.FromSeconds(60);

    private readonly IServiceProvider _sp;
    private readonly ScenarioReport _report;
    private readonly ScenarioRunner _runner;
    private readonly Guid _tenantId;
    private readonly TenantScope _scope;
    private readonly Employee _ceo;
    private readonly string _folder;
    private readonly string _password;

    public Action<ScenarioReport>? Checkpoint { get; set; }

    public BackupScenario(
        IServiceProvider sp, ScenarioReport report, Guid tenantId, Guid ceoId, string folder, string password)
    {
        _sp = sp;
        _report = report;
        _runner = new ScenarioRunner(sp, report);
        _tenantId = tenantId;
        _scope = TenantScope.Create(tenantId);
        _ceo = Employee.ForAuthorization(ceoId, tenantId, Position.CreateSystemRole(SystemRole.Ceo));
        _folder = Path.GetFullPath(folder);
        _password = password;
    }

    private void Flush() => Checkpoint?.Invoke(_report);

    public async Task RunAsync(CancellationToken ct = default)
    {
        var uc = _sp.GetRequiredService<BackupAccessUseCase>();
        var inbox = _sp.GetRequiredService<INotificationInbox>();
        var clock = _sp.GetRequiredService<IServerClock>();
        // Ekrandakı ilə EYNİ işçi: hosted nüsxə tapılmasa DI-dan yenisi qurulur.
        var worker = _sp.GetServices<IHostedService>().OfType<BackupSchedulerWorker>().FirstOrDefault()
            ?? ActivatorUtilities.CreateInstance<BackupSchedulerWorker>(_sp);
        var (startedAt, _) = await clock.NowAsync(ct).ConfigureAwait(false);
        Directory.CreateDirectory(_folder);

        // ── 1. Vəziyyət ──
        BackupStatus? status = null;
        if (!await Step("Vəziyyət oxunur", async () =>
            {
                status = await uc.GetStatusAsync(_tenantId, _ceo, ct).ConfigureAwait(false);
                return status.Settings is null ? "quraşdırılmayıb" : $"quraşdırılıb: {status.Settings.FolderPath}";
            }).ConfigureAwait(false) || status is null)
        {
            Flush();
            return;
        }

        var firstRun = status.Settings is null;
        if (firstRun)
        {
            if (!await FirstDayAsync(uc, ct).ConfigureAwait(false)) { Flush(); return; }
        }
        else
        {
            _report.Note("Təkrar qaçış: quraşdırma artıq var — qısa şifrə, ilk quraşdırma və " +
                         "«heç vaxt nüsxə olmayıb» bildirişi addımları atlanır.");
            if (!string.Equals(status.Settings!.FolderPath, _folder, StringComparison.OrdinalIgnoreCase))
                await Step("Qovluq ssenarinin qovluğuna dəyişdirilir", async () =>
                {
                    var s = await uc.ChangeFolderAsync(_tenantId, _ceo, _folder, ct).ConfigureAwait(false);
                    return s.FolderPath;
                }, timeout: ProbeStep).ConfigureAwait(false);
        }
        Flush();

        // Nüsxə köhnəlibsə (heç vaxt alınmayıb və ya 26 saatdan çox) və qovluq əlçatmazdırsa,
        // gecə işçisi CEO-ya gündə BİR bildiriş göndərməlidir.
        if (status.IsStale)
            await WithFolderUnwritableAsync(() => Step(
                "Gecə işçisi: nüsxə köhnəlib, qovluğa yazmaq olmur → CEO-ya BİR bildiriş", async () =>
                {
                    var first = await worker.RunTenantAsync(_scope, ct).ConfigureAwait(false);
                    var second = await worker.RunTenantAsync(_scope, ct).ConfigureAwait(false);   // eyni gün, ikinci tur
                    if (first is not null || second is not null)
                        throw new InvalidOperationException("Qovluğa yazmaq olmadığı halda nüsxə yaradıldı.");

                    var alerts = (await inbox.ListRecentAsync(_scope, _ceo.Id, 50, ct).ConfigureAwait(false))
                        .Where(n => n.Category == BackupSchedulerWorker.CategoryBackup
                                    && n.TitleAz == "Ehtiyat nüsxə alınmır"
                                    && n.CreatedAt >= startedAt.AddSeconds(-5))
                        .ToList();
                    if (alerts.Count != 1)
                        throw new InvalidOperationException($"{alerts.Count} bildiriş (1 gözlənirdi — gündə bir dəfə).");
                    return $"«{alerts[0].TitleAz}»{(alerts[0].IsCritical ? " [kritik]" : "")}: {Short(alerts[0].BodyAz)}";
                }, timeout: ProbeStep)).ConfigureAwait(false);
        else
            _report.Note("Nüsxə təzədir — «köhnəlib → bildiriş» addımı bu qaçışda yoxlanmır.");
        Flush();

        // ── 2. Gecə işçisi: səhər tutması və təkrarsızlıq ──
        await Step("Gecə işçisi: bu yuva üçün nüsxə yoxdursa alınır (səhər tutması)", async () =>
        {
            var taken = await worker.RunTenantAsync(_scope, ct).ConfigureAwait(false);
            if (taken is not null)
                return $"gecə nüsxəsi alındı: {Path.GetFileName(taken.StorageRef)} ({taken.SizeBytes / 1024} KB)";

            // Yuva artıq örtülübsə (təkrar qaçış və ya prosesin öz işçisi qabaqladı) — bu da düzgündür,
            // amma YALNIZ həqiqətən bu yuvadan sonra uğurlu nüsxə varsa.
            var s = await uc.GetStatusAsync(_tenantId, _ceo, ct).ConfigureAwait(false);
            if (firstRun && s.Settings?.LastSuccessAt is null)
                throw new InvalidOperationException("Heç vaxt nüsxə olmayıb, qovluq yazıla bilir — amma gecə işçisi nüsxə almadı.");
            return $"yuva artıq örtülüb (son uğur {s.Settings?.LastSuccessAt:yyyy-MM-dd HH:mm} UTC) — yeni nüsxə lazım deyil";
        }, timeout: LongStep).ConfigureAwait(false);

        await Step("Gecə işçisi: ikinci tur eyni yuva üçün təkrar nüsxə almır", async () =>
        {
            var again = await worker.RunTenantAsync(_scope, ct).ConfigureAwait(false);
            if (again is not null)
                throw new InvalidOperationException($"İkinci nüsxə alındı: {again.StorageRef}");
            return "yeni nüsxə yoxdur";
        }, timeout: LongStep).ConfigureAwait(false);
        Flush();

        // ── 3. «İndi Nüsxə Yarat» + siyahı + yoxlama ──
        BackupRecord? manual = null;
        await Step("«İndi Nüsxə Yarat»", async () =>
        {
            manual = await uc.CreateNowAsync(_tenantId, _ceo, ct).ConfigureAwait(false);
            var info = new FileInfo(manual.StorageRef);
            if (!info.Exists) throw new InvalidDataException("Qeyd var, fayl yoxdur: " + manual.StorageRef);
            if (info.Length != manual.SizeBytes)
                throw new InvalidDataException($"Fayl ölçüsü qeyddən fərqlidir: {info.Length} ≠ {manual.SizeBytes}");
            return $"{info.Name} · {info.Length / 1024} KB · {manual.Checksum[..Math.Min(20, manual.Checksum.Length)]}…";
        }, timeout: LongStep).ConfigureAwait(false);
        Flush();
        if (manual is null) return;
        // Lambda-lar null-olmayan yerli dəyişəni tutur — `manual` sonradan dəyişmir.
        var created = manual;
        _report.Note("İzolyasiya yoxlaması üçün fayl: " + created.StorageRef);

        await Step("Nüsxə siyahıda görünür və fayl yerindədir", async () =>
        {
            var points = await uc.RestorePointsAsync(_tenantId, _ceo, ct: ct).ConfigureAwait(false);
            var point = points.FirstOrDefault(p => p.Record.Id == created.Id)
                ?? throw new InvalidDataException("Yeni nüsxə siyahıda yoxdur.");
            if (point.FileState != BackupFileState.Present)
                throw new InvalidDataException($"Fayl vəziyyəti: {point.FileState}");
            return $"{points.Count} nüsxə; bu: «{point.LabelAz}», {point.FileState}";
        }).ConfigureAwait(false);

        await Step("Səhv bərpa şifrəsi ilə yoxlama", () => Rejectable(
            () => uc.VerifyAsync(_tenantId, _ceo, created, _password + "x", ct), "səhv şifrə ilə AÇILDI"),
            Expect.Rejected, LongStep).ConfigureAwait(false);

        await Step("Düzgün şifrə ilə tam yoxlama", async () =>
            Describe(await uc.VerifyAsync(_tenantId, _ceo, created, _password, ct).ConfigureAwait(false)),
            timeout: LongStep).ConfigureAwait(false);
        Flush();

        // ── 4. Bərpa şifrəsinin dəyişməsi ──
        var next = _password + "-yeni";
        await Step("Səhv cari şifrə ilə şifrə dəyişmə", () => Rejectable(
            () => uc.ChangePasswordAsync(_tenantId, _ceo, _password + "x", next, ct), "səhv cari şifrə ilə DƏYİŞDİ"),
            Expect.Rejected, LongStep).ConfigureAwait(false);

        var changed = await Step("Bərpa şifrəsi dəyişdirilir", async () =>
        {
            await uc.ChangePasswordAsync(_tenantId, _ceo, _password, next, ct).ConfigureAwait(false);
            return "dəyişdirildi";
        }, timeout: LongStep).ConfigureAwait(false);

        if (changed)
        {
            await Step("Köhnə nüsxə YENİ şifrə ilə açılır (bazadakı açar)", async () =>
                Describe(await uc.VerifyAsync(_tenantId, _ceo, created, next, ct).ConfigureAwait(false)),
                timeout: LongStep).ConfigureAwait(false);

            // Fayl öz gizli açarını (KÖHNƏ şifrə ilə qorunan) daşıyır — baza itsə belə fayl + o
            // vaxtkı şifrə kifayətdir. Nəticə: şifrə dəyişmək KÖHNƏ faylların şifrəsini dəyişmir.
            await Step("Köhnə nüsxə KÖHNƏ şifrə ilə də açılır (faylın öz açarı)", async () =>
                Describe(await uc.VerifyAsync(_tenantId, _ceo, created, _password, ct).ConfigureAwait(false))
                + " — gözlənilən: şifrə dəyişmə köhnə faylları yenidən şifrələmir",
                timeout: LongStep).ConfigureAwait(false);

            BackupRecord? after = null;
            await Step("Şifrə dəyişəndən sonra yeni nüsxə", async () =>
            {
                after = await uc.CreateNowAsync(_tenantId, _ceo, ct).ConfigureAwait(false);
                return Path.GetFileName(after.StorageRef);
            }, timeout: LongStep).ConfigureAwait(false);

            if (after is { } fresh)
                await Step("Yeni nüsxə KÖHNƏ şifrə ilə açılmır", () => Rejectable(
                    () => uc.VerifyAsync(_tenantId, _ceo, fresh, _password, ct), "köhnə şifrə ilə AÇILDI"),
                    Expect.Rejected, LongStep).ConfigureAwait(false);

            await Step("Şifrə ilkin dəyərinə qaytarılır (növbəti qaçış üçün)", async () =>
            {
                await uc.ChangePasswordAsync(_tenantId, _ceo, next, _password, ct).ConfigureAwait(false);
                return "qaytarıldı";
            }, timeout: LongStep).ConfigureAwait(false);
        }
        Flush();

        // ── 5. Qovluq xətaları ──
        await Step("Qovluğu əlçatmaz şəbəkə yoluna dəyişmək", () => Rejectable(
            () => uc.ChangeFolderAsync(_tenantId, _ceo, UnreachableFolder, ct), "əlçatmaz qovluq QƏBUL EDİLDİ"),
            Expect.Rejected, ProbeStep).ConfigureAwait(false);

        await WithFolderUnwritableAsync(() => Step("Qovluğa yazmaq olmur → «İndi Nüsxə Yarat»", () => Rejectable(
            () => uc.CreateNowAsync(_tenantId, _ceo, ct), "yazma qadağası olduğu halda nüsxə ALINDI"),
            Expect.Rejected, ProbeStep)).ConfigureAwait(false);

        await Step("İcazə qayıdıb → vəziyyət yenə «yazıla bilir»", async () =>
        {
            var s = await uc.GetStatusAsync(_tenantId, _ceo, ct).ConfigureAwait(false);
            if (s.Folder?.IsWritable != true)
                throw new InvalidOperationException("Qovluq qayıdıb, amma ekran hələ də əlçatmaz deyir: " + s.Folder?.Problem);
            return $"son uğur {s.Settings?.LastSuccessAt:HH:mm:ss} UTC; son xəta: {Short(s.Settings?.LastError) ?? "yoxdur"}";
        }, timeout: ProbeStep).ConfigureAwait(false);
        Flush();
    }

    /// <summary>İlk gün: qısa şifrə və əlçatmaz qovluq rədd edilir, sonra quraşdırma aparılır.</summary>
    private async Task<bool> FirstDayAsync(BackupAccessUseCase uc, CancellationToken ct)
    {
        await Step("11 simvolluq bərpa şifrəsi", async () =>
        {
            await uc.ConfigureAsync(_tenantId, _ceo, _folder, "qisa-sifre1", ct).ConfigureAwait(false);
            return "qısa şifrə QƏBUL EDİLDİ";
        }, Expect.Rejected).ConfigureAwait(false);

        await Step("Əlçatmaz şəbəkə qovluğu ilə quraşdırma", () => Rejectable(
            () => uc.ConfigureAsync(_tenantId, _ceo, UnreachableFolder, _password, ct), "əlçatmaz qovluq QƏBUL EDİLDİ"),
            Expect.Rejected, ProbeStep).ConfigureAwait(false);

        return await Step("Qovluq + bərpa şifrəsi ilə quraşdırılır", async () =>
        {
            var s = await uc.ConfigureAsync(_tenantId, _ceo, _folder, _password, ct).ConfigureAwait(false);
            return $"{s.FolderPath} · açar {s.KeyFingerprint}";
        }, timeout: ProbeStep).ConfigureAwait(false);
    }

    /// <summary>
    /// Qovluğa YAZMA icazəsini müvəqqəti qadağan edir — «server qovluğunda icazə itdi» halı.
    /// <para>
    /// <b>Niyə adını dəyişmək yox:</b> ilk qaçışda qovluq başqa ada köçürüldü və yoxlama onu
    /// yenidən YARATDI (<c>Directory.CreateDirectory</c> — lokal qovluq üçün bu, düzgün
    /// özünü-bərpadır), nəticədə «əlçatmaz» hal heç yaranmadı. Qadağa isə yaradılmanı da,
    /// yazını da bağlayır. Addımdan sonra HƏR HALDA götürülür.
    /// </para>
    /// </summary>
    private async Task WithFolderUnwritableAsync(Func<Task<bool>> step)
    {
        var dir = new DirectoryInfo(_folder);
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.WriteData | FileSystemRights.AppendData,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);

        var acl = dir.GetAccessControl();
        acl.AddAccessRule(rule);
        dir.SetAccessControl(acl);
        try { await step().ConfigureAwait(false); }
        finally
        {
            var restored = dir.GetAccessControl();
            restored.RemoveAccessRuleSpecific(rule);
            dir.SetAccessControl(restored);
        }
    }

    private Task<bool> Step(string name, Func<Task<string>> run, Expect expect = Expect.Succeeds, TimeSpan? timeout = null) =>
        _runner.RunAsync(new ScenarioStep
        {
            Role = RoleLabel,
            Area = Area,
            Name = name,
            Expectation = expect,
            Timeout = timeout,
            Run = run,
        });

    /// <summary>
    /// Nüsxə mühərrikinin rədd cavabları <see cref="BackupException"/>-dır; hesabat isə biznes
    /// rəddini <see cref="InvalidOperationException"/> kimi tanıyır. Mesaj olduğu kimi saxlanır.
    /// </summary>
    private static async Task<string> Rejectable<T>(Func<Task<T>> action, string ifItPassed)
    {
        try { await action().ConfigureAwait(false); }
        catch (BackupException ex) { throw new InvalidOperationException(ex.Message, ex); }
        return ifItPassed;
    }

    private static async Task<string> Rejectable(Func<Task> action, string ifItPassed)
    {
        try { await action().ConfigureAwait(false); }
        catch (BackupException ex) { throw new InvalidOperationException(ex.Message, ex); }
        return ifItPassed;
    }

    private static string Describe(BackupVerification v)
    {
        if (!v.IsIntact)
            throw new InvalidDataException("Yoxlamadan keçmədi: " + string.Join("; ", v.Problems.Take(5)));
        return $"tam: {v.TableCount} cədvəl, {v.RowCount} sətir, snapshot {v.SnapshotAtUtc:HH:mm:ss} UTC";
    }

    private static string? Short(string? text) =>
        text is null ? null : text.Length <= 160 ? text : text[..160] + "…";
}
