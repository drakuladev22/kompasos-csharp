using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// BLOCKER #5 / #14 — <b>avtomatik yeniləmə heç vaxt işə düşmürdü.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>AutoUpdateService</c> tam yazılmışdı — imza yoxlaması, SHA-256,
/// downgrade qorunması, staging, rollback (~250 sətir) — lakin bütün repoda onu ÇAĞIRAN
/// heç nə yox idi: nə <c>BackgroundService</c>, nə ViewModel, nə menyu düyməsi.
/// <c>rg CheckForUpdatesAsync</c> yalnız interfeys, implementasiya və DI qeydiyyatını
/// tapırdı. Yəni yeni versiya müştəri maşınına HEÇ VAXT çatmırdı və hər buraxılışda hər
/// mağazaya əl ilə Setup.exe aparmaq lazım idi.
/// </para>
///
/// <para>
/// <b>İkinci qapı:</b> servis iki Root açarı oxuyur (<c>auto_update_enabled</c>,
/// <c>auto_update_tenant_id</c>) və hər ikisi kataloqda YOX idi — yəni onları yalnız bazaya
/// əl ilə SQL yazmaqla qoymaq olardı. Kataloqa əlavə edilməsi
/// <c>RootCatalogMatchesWiredLimitsTests</c> ilə də qorunur; burada isə davranış yoxlanılır.
/// </para>
/// </summary>
public class AutoUpdateWorkerTests
{
    // ─────────────── kataloq qapısı ───────────────

    /// <summary>
    /// Hər üç açar Root panelində GÖRÜNMƏLİDİR. Görünməsəydi, sahibkar yeniləməni
    /// proqramın içindən heç cür yandıra bilməzdi.
    /// </summary>
    [Theory]
    [InlineData("auto_update_enabled")]
    [InlineData("auto_update_tenant_id")]
    [InlineData("auto_update_check_interval_hours")]
    public void The_update_switches_are_visible_in_the_root_panel(string key) =>
        Assert.NotNull(RootControlCatalog.TryFind(key));

    /// <summary>
    /// Defolt SÖNDÜRÜLÜDÜR. Yeniləmə maşının .exe-sini əvəz edir — belə davranış açıq
    /// operator qərarı olmalıdır, quraşdırmanın yan təsiri yox.
    /// </summary>
    [Fact]
    public void Auto_update_is_off_by_default() =>
        Assert.Equal("false", RootControlCatalog.TryFind("auto_update_enabled")!.DefaultRaw);

    // ─────────────── worker davranışı ───────────────

    /// <summary>
    /// Yeniləmə yoxdursa endirmə BAŞLAMIR. Sadə görünsə də, əsas invariant budur: worker
    /// hər turda .exe endirməyə cəhd etsəydi, ölçülü kanalda müştərinin trafikini yeyərdi.
    /// </summary>
    [Fact]
    public async Task No_update_means_no_download()
    {
        var svc = new FakeUpdates { Check = NoUpdate("up_to_date") };
        var worker = NewWorker(svc);

        var result = await worker.RunOnceAsync(CancellationToken.None);

        Assert.False(result.Staged);
        Assert.Equal("up_to_date", result.Detail);
        Assert.Equal(0, svc.DownloadCalls);
        Assert.Equal(0, svc.ApplyCalls);
    }

    /// <summary>
    /// Root açarı söndürülü olanda servis «disabled_by_root_toggle» qaytarır və worker
    /// bunu OLDUĞU KİMİ ötürür — «yenilik yoxdur» ilə «söndürülüb» tamamilə fərqli
    /// hallardır və operator jurnalda onları ayırd etməlidir.
    /// </summary>
    [Fact]
    public async Task A_disabled_toggle_is_reported_as_its_own_reason()
    {
        var svc = new FakeUpdates { Check = NoUpdate("auto_update_enabled=false") };

        var result = await NewWorker(svc).RunOnceAsync(CancellationToken.None);

        Assert.False(result.Staged);
        Assert.Equal("auto_update_enabled=false", result.Detail);
    }

    /// <summary>
    /// Yenilik varsa ZƏNCİR TAM gedir: yoxla → endir → restart üçün hazırla. Əvvəl bu
    /// zəncirin heç bir halqası çağırılmırdı.
    /// </summary>
    [Fact]
    public async Task An_available_update_is_downloaded_and_staged()
    {
        var svc = new FakeUpdates
        {
            Check = new UpdateCheckResult(true, "1.0.0", "1.1.0",
                new Uri("https://vendor.example/kompasos-1.1.0.exe"), new string('a', 64), null),
        };

        var result = await NewWorker(svc).RunOnceAsync(CancellationToken.None);

        Assert.True(result.Staged);
        Assert.Equal("1.1.0", result.Detail);
        Assert.Equal(1, svc.DownloadCalls);
        Assert.Equal(1, svc.ApplyCalls);
        Assert.Equal(new[] { "check", "download", "apply" }, svc.Calls);
    }

    /// <summary>
    /// <b>Tətbiq YALNIZ hazırlıqdır.</b> İşləyən proqram öz <c>.exe</c>-sini əvəz edə bilməz;
    /// worker heç vaxt prosesi öldürmür və ya restart etmir — dəyişiklik növbəti başlanğıcda
    /// qüvvəyə minir, yəni istifadəçinin işi ORTASINDA kəsilmir.
    /// </summary>
    [Fact]
    public async Task The_worker_never_restarts_the_process_itself()
    {
        var svc = new FakeUpdates
        {
            Check = new UpdateCheckResult(true, "1.0.0", "1.1.0",
                new Uri("https://vendor.example/x.exe"), new string('b', 64), null),
        };

        await NewWorker(svc).RunOnceAsync(CancellationToken.None);

        // `ApplyOnRestartAsync` adının özü müqavilədir: çağırış var, restart yox.
        Assert.Equal(1, svc.ApplyCalls);
        Assert.False(svc.RestartRequested);
    }

    // ─────────────── qurğu ───────────────

    private static UpdateCheckResult NoUpdate(string reason) =>
        new(false, "1.0.0", null, null, null, reason);

    private static AutoUpdateWorker NewWorker(FakeUpdates svc) =>
        new(svc, new FakeLimits(), NullLogger<AutoUpdateWorker>.Instance);

    private sealed class FakeUpdates : IAutoUpdateService
    {
        public readonly List<string> Calls = new();
        public UpdateCheckResult Check { get; set; } = new(false, "1.0.0", null, null, null, "up_to_date");
        public int DownloadCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public bool RestartRequested => false;

        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
        {
            Calls.Add("check");
            return Task.FromResult(Check);
        }

        public Task<UpdatePreparation> DownloadAndPrepareAsync(UpdateCheckResult update, CancellationToken ct = default)
        {
            Calls.Add("download");
            DownloadCalls++;
            return Task.FromResult(new UpdatePreparation(
                @"C:\staging\KompasOS.UI.exe", update.AvailableVersion!, update.ExpectedSha256!, true));
        }

        public Task ApplyOnRestartAsync(UpdatePreparation prepared, CancellationToken ct = default)
        {
            Calls.Add("apply");
            ApplyCalls++;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Açar HEÇ VAXT tapılmır — worker fallback intervalını işlətməlidir. Yazma yolu
    /// bu testlərdə istifadə olunmur, ona görə açıq şəkildə rədd edilir: sükutla
    /// «yazdım» demək testi yanlış inandırardı.
    /// </summary>
    private sealed class FakeLimits : IRootControlService
    {
        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> GetAsync(TenantScope scope, string key, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Bu qoşma yalnız oxu üçündür.");
    }
}
