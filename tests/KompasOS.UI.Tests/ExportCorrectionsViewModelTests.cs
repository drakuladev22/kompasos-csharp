using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Exports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Exports;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-62 — export manual düzəlişləri ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ExportPreflightUseCase.RecordCorrectionAsync</c> /
/// <c>ListCorrectionsAsync</c> tam yazılmışdı, DB cədvəli və
/// <c>can_manage_export_corrections</c> flag-i mövcud idi — lakin çağıran YOX idi. HR aylıq
/// tabeldəki səhvi düzəltmək üçün yeganə yol bazaya əl ilə müdaxilə olardı.
/// </para>
/// </summary>
public class ExportCorrectionsViewModelTests
{
    private static readonly Guid Employee = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static (ExportCorrectionsViewModel Vm, RecordingCorrections Repo) Build(
        bool hasPermission = true)
    {
        var repo = new RecordingCorrections();
        var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.HrAdmin, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618

        var perms = hasPermission ? (IPermissionService)new AllowAll() : new DenyAll();
        var uc = new ExportPreflightUseCase(repo, new NoopAudit(), new FixedClock(), perms);
        var vm = new ExportCorrectionsViewModel(uc, actor, NullLogger<ExportCorrectionsViewModel>.Instance);
        return (vm, repo);
    }

    /// <summary>
    /// Qısa səbəb BAZAYA ÜMUMİYYƏTLƏ getmir. DB CHECK onsuz da rədd edərdi, amma səbəbi
    /// qaytarmazdı və istifadəçi yazdığı mətni itirərdi.
    /// </summary>
    [Fact]
    public async Task Short_reason_is_rejected_before_touching_the_database()
    {
        var (vm, repo) = Build();
        vm.EmployeeIdText = Employee.ToString();
        vm.NewValue = "480";
        vm.Reason = "qısa";

        await vm.RecordCommand.ExecuteAsync(null);

        Assert.Empty(repo.Saved);
        Assert.Contains("simvol", vm.StatusMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Invalid_employee_id_is_rejected_with_a_reason()
    {
        var (vm, repo) = Build();
        vm.EmployeeIdText = "belə-uuid-yoxdur";
        vm.Reason = new string('a', ExportPreflightUseCase.MinReasonLength);

        await vm.RecordCommand.ExecuteAsync(null);

        Assert.Empty(repo.Saved);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    }

    [Fact]
    public async Task Valid_correction_is_written_and_the_list_reloads()
    {
        var (vm, repo) = Build();
        vm.EmployeeIdText = Employee.ToString();
        vm.FieldCode = "worked_minutes";
        vm.OldValue = "420";
        vm.NewValue = "480";
        vm.Reason = "Kamera qeydi ilə uyğunsuzluq düzəldildi";

        await vm.RecordCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.Saved);
        Assert.Equal(Employee, saved.EmployeeId);
        Assert.Equal("420", saved.OldValue);
        Assert.Equal("480", saved.NewValue);
        Assert.Single(vm.Corrections);
    }

    /// <summary>İcazəsiz aktor üçün form ÜMUMİYYƏTLƏ görünmür («görmək = səlahiyyət»).</summary>
    [Fact]
    public void Form_is_hidden_without_the_permission()
    {
        var (allowed, _) = Build(hasPermission: true);
        Assert.True(allowed.CanManageCorrections);

        var actor = new CurrentActorContext();
#pragma warning disable CS0618
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.StoreManager, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
        var vm = new ExportCorrectionsViewModel(
            new ExportPreflightUseCase(new RecordingCorrections(), new NoopAudit(), new FixedClock(), new DenyAll()),
            actor, NullLogger<ExportCorrectionsViewModel>.Instance);

        Assert.False(vm.CanManageCorrections);
    }

    /// <summary>
    /// Oxu sınanda SÜKUTLA boş siyahı göstərilmir — «düzəliş yoxdur» ilə «oxuya bilmədik»
    /// fərqli hallardır və ikincisi görünməsə HR səhv qərar verər.
    /// </summary>
    [Fact]
    public async Task Read_failure_is_surfaced_not_shown_as_empty()
    {
        var actor = new CurrentActorContext();
#pragma warning disable CS0618
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.HrAdmin, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
        var vm = new ExportCorrectionsViewModel(
            new ExportPreflightUseCase(new ThrowingCorrections(), new NoopAudit(), new FixedClock(), new AllowAll()),
            actor, NullLogger<ExportCorrectionsViewModel>.Instance);

        await vm.LoadAsync();

        Assert.Empty(vm.Corrections);
        Assert.Contains("oxunmadı", vm.StatusMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private sealed class RecordingCorrections : IExportCorrectionRepository
    {
        public List<ExportCorrection> Saved { get; } = new();

        public Task SaveAsync(ExportCorrection correction, CancellationToken ct = default)
        {
            Saved.Add(correction);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
            Guid tenantId, string exportType, DateOnly start, DateOnly end, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ExportCorrection>>(Saved.ToArray());
    }

    private sealed class ThrowingCorrections : IExportCorrectionRepository
    {
        public Task SaveAsync(ExportCorrection correction, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");

        public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
            Guid tenantId, string exportType, DateOnly start, DateOnly end, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class DenyAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }
}
