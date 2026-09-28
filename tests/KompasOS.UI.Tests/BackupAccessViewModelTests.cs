using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Backup;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Ehtiyat Nüsxə» ekranı (2026-09-27): quraşdırma axını, bərpa şifrəsi qaydası, səhv şifrə
/// halında açıq cavab və saxta bərpa düyməsinin olmaması.
/// </summary>
public class BackupAccessViewModelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 27, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Configuring_passes_the_chosen_folder_and_password_to_the_engine()
    {
        var f = new Fixture();
        var vm = f.Vm();
        vm.PickFolder = _ => @"\\server\nusxeler";
        vm.AskNewPassword = (_, _) => "uzun-berpa-sifresi-2026";

        await vm.ConfigureCommand.ExecuteAsync(null);

        Assert.Equal(@"\\server\nusxeler", f.Setup.LastFolder);
        Assert.Equal("uzun-berpa-sifresi-2026", f.Setup.LastPassword);
        Assert.True(vm.IsConfigured);
    }

    /// <summary>
    /// Canlı yoxlama (2026-09-27): 026 miqrasiyası olmadan ekran «Quraşdır»ı aktiv göstərirdi,
    /// səbəb yalnız alt sətirdə idi. İndi səbəb kartdadır və bütün əmrlər bağlıdır.
    /// </summary>
    [Fact]
    public async Task Missing_schema_shows_the_reason_instead_of_the_setup_button()
    {
        var f = new Fixture { SchemaMissing = true };
        var vm = f.Vm();

        await vm.LoadAsync();

        Assert.True(vm.IsUnavailable);
        Assert.Contains("026-backup-settings.sql", vm.UnavailableReason);
        Assert.False(vm.ShowsSetup);
        Assert.False(vm.ConfigureCommand.CanExecute(null));
        Assert.False(vm.CreateNowCommand.CanExecute(null));
        Assert.Null(vm.StatusMessage);

        // Miqrasiya tətbiq olunandan sonra «Yenilə» ekranı adi quraşdırma halına qaytarır.
        f.SchemaMissing = false;
        await vm.LoadAsync();

        Assert.False(vm.IsUnavailable);
        Assert.True(vm.ShowsSetup);
        Assert.True(vm.ConfigureCommand.CanExecute(null));
    }

    /// <summary>Qovluq seçilməyibsə açar yaradılmır və heç nə yazılmır.</summary>
    [Fact]
    public async Task Cancelling_the_folder_choice_configures_nothing()
    {
        var f = new Fixture();
        var vm = f.Vm();
        vm.PickFolder = _ => null;
        vm.AskNewPassword = (_, _) => throw new InvalidOperationException("şifrə soruşulmamalı idi");

        await vm.ConfigureCommand.ExecuteAsync(null);

        Assert.Null(f.Setup.LastFolder);
    }

    [Fact]
    public async Task A_wrong_password_on_verify_is_reported_as_a_problem()
    {
        var f = new Fixture { Configured = true, WrongPassword = true };
        f.Records.Add(new BackupRecord(Guid.NewGuid(), f.Tenant, @"D:\n\a.kbak", 2048, "sha256:ab", BackupType.Nightly, T0, 30));
        var vm = f.Vm();
        await vm.LoadAsync();
        vm.AskExistingPassword = (_, _) => "sehv-sifre-123456";
        (string Title, string Message, bool Problem)? report = null;
        vm.Report = (t, m, p) => report = (t, m, p);

        await vm.VerifyCommand.ExecuteAsync(vm.Points.Single());

        Assert.NotNull(report);
        Assert.True(report!.Value.Problem);
        Assert.Contains("şifrəsi", report.Value.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Old_fake_rows_are_shown_as_never_written_and_cannot_be_verified()
    {
        var f = new Fixture { Configured = true };
        f.Records.Add(new BackupRecord(Guid.NewGuid(), f.Tenant, "pending://x/y", 0, "sha256:pending", BackupType.Manual, T0, 30));
        var vm = f.Vm();

        await vm.LoadAsync();

        var row = vm.Points.Single();
        Assert.False(row.IsVerifiable);
        Assert.Contains("heç vaxt yazılmayıb", row.FileStateText, StringComparison.Ordinal);
    }

    /// <summary>Saxta «Bərpa et» qayıtmasın: ViewModel-də bərpa komandası yoxdur.</summary>
    [Fact]
    public void There_is_no_restore_command()
    {
        Assert.Null(typeof(BackupAccessViewModel).GetProperty("RestoreCommand"));
    }

    [Theory]
    [InlineData(SecretKind.RecoveryPassword, "qisa", "qisa", false)]
    [InlineData(SecretKind.RecoveryPassword, "uzun-berpa-sifresi", "uzun-berpa-sifresi", true)]
    [InlineData(SecretKind.RecoveryPassword, "uzun-berpa-sifresi", "ferqli-tekrar-sifre", false)]
    [InlineData(SecretKind.RecoveryPasswordCheck, "istenilen", null, true)]
    public void Recovery_password_prompt_rules(SecretKind kind, string secret, string? confirm, bool acceptable)
    {
        Assert.Equal(acceptable, SecretInputRules.IsAcceptable(kind, secret, confirm));
    }

    // ─── qurğu ───

    private sealed class Fixture
    {
        public Guid Tenant { get; } = Guid.NewGuid();
        public bool Configured { get; set; }
        public bool WrongPassword { get; set; }
        public bool SchemaMissing { get; set; }
        public List<BackupRecord> Records { get; } = new();
        public StubSetup Setup { get; }

        public Fixture() => Setup = new StubSetup(this);

        public BackupAccessViewModel Vm()
        {
            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var scope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Ceo, scope, StoreScope.AllStores(scope));
#pragma warning restore CS0618
            actor.SetOverrides(new HashSet<Permission> { Permission.CanManageBackups }, new HashSet<Permission>());

            var uc = new BackupAccessUseCase(new Catalog(this), new Ops(this), Setup, new Clock(), new NullAudit());
            var vm = new BackupAccessViewModel(uc, actor, NullLogger<BackupAccessViewModel>.Instance)
            {
                Report = (_, _, _) => { },
                Confirm = (_, _) => true,
            };
            return vm;
        }
    }

    private sealed class Catalog : IBackupCatalog
    {
        private readonly Fixture _f;
        public Catalog(Fixture f) => _f = f;
        public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BackupRecord>>(_f.Records.ToList());
    }

    private sealed class Ops : IBackupOperations
    {
        private readonly Fixture _f;
        public Ops(Fixture f) => _f = f;

        public Task<BackupRecord> CreateAsync(TenantScope scope, BackupType type, CancellationToken ct = default) =>
            throw new NotSupportedException("Bu testdə nüsxə alınmır.");

        public Task<BackupVerification> VerifyAsync(TenantScope scope, BackupRecord record, string password, CancellationToken ct = default) =>
            _f.WrongPassword
                ? throw new BackupWrongPasswordException()
                : Task.FromResult(new BackupVerification(3, 10, T0, Array.Empty<string>()));

        public Task<IReadOnlyDictionary<Guid, BackupFileState>> InspectFilesAsync(IReadOnlyList<BackupRecord> records, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, BackupFileState>>(records.ToDictionary(
                r => r.Id,
                r => r.StorageRef.StartsWith("pending://", StringComparison.Ordinal) ? BackupFileState.NeverWritten : BackupFileState.Present));
    }

    private sealed class StubSetup : IBackupSetup
    {
        private readonly Fixture _f;
        public StubSetup(Fixture f) => _f = f;
        public string? LastFolder { get; private set; }
        public string? LastPassword { get; private set; }

        public Task<BackupSettings?> GetSettingsAsync(TenantScope scope, CancellationToken ct = default) =>
            _f.SchemaMissing ? throw new BackupSchemaMissingException() :
            Task.FromResult<BackupSettings?>(_f.Configured
                ? new BackupSettings(scope.TenantId, LastFolder ?? @"D:\n", "sha256:fp", T0, T0, null, null)
                : null);

        public Task<BackupSettings> ConfigureAsync(TenantScope scope, string folderPath, string password, Guid actorId, CancellationToken ct = default)
        {
            LastFolder = folderPath;
            LastPassword = password;
            _f.Configured = true;
            return Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));
        }

        public Task<BackupSettings> ChangeFolderAsync(TenantScope scope, string folderPath, Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(new BackupSettings(scope.TenantId, folderPath, "sha256:fp", T0, null, null, null));

        public Task ChangePasswordAsync(TenantScope scope, string current, string next, Guid actorId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<BackupFolderProbe> ProbeFolderAsync(string folderPath, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new BackupFolderProbe(true, null));
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
