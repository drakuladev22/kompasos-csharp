using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Drive anbarı REAL sxemdə, REAL sətirlərlə — YALNIZ atılacaq lokal klasterdə (yaddaş:
/// reference-local-postgres-throwaway). `KOMPASOS_THROWAWAY_PG_DSN` + `KOMPASOS_THROWAWAY_TENANT`
/// yoxdursa erkən qayıdır; host localhost deyilsə RƏDD edir — canlı/paylaşılan bazaya yazmasın.
/// </summary>
[Trait("Requires", "ThrowawayPostgres")]
public sealed class LiveBackupDriveCopyStoreTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_THROWAWAY_PG_DSN");
    private static readonly string? TenantText = Environment.GetEnvironmentVariable("KOMPASOS_THROWAWAY_TENANT");

    /// <summary>Review Focus #4 — ikinci götürmə eyni nüsxəni ALMIR.</summary>
    [Fact]
    public async Task A_second_claim_does_not_get_the_same_record()
    {
        if (!Ready(out var store, out var scope)) return;
        try
        {
            await store.SetEnabledAsync(scope, true, CancellationToken.None);

            var first = await store.TryClaimNextAsync(scope, "PC-1", Array.Empty<Guid>(), CancellationToken.None);
            var second = await store.TryClaimNextAsync(scope, "PC-2", Array.Empty<Guid>(), CancellationToken.None);

            Assert.NotNull(first);
            Assert.True(second is null || second.RecordId != first!.RecordId);

            await store.MarkUploadedAsync(scope, first!.RecordId, "live-file", Guid.NewGuid(), CancellationToken.None);
            var row = Assert.Single(await store.ReadRecordsAsync(scope, new[] { first.RecordId }, CancellationToken.None));
            Assert.Equal("live-file", row.FileId);
            Assert.Equal("live-file", (await store.ReadDriveRefAsync(scope, first.RecordId, CancellationToken.None))!.FileId);
            Assert.NotNull(await store.ReadSummaryAsync(scope, CancellationToken.None));
        }
        finally
        {
            await ResetAsync(scope);
        }
    }

    private static bool Ready(out BackupDriveCopyStore store, out TenantScope scope)
    {
        store = null!;
        scope = null!;
        if (string.IsNullOrWhiteSpace(Dsn) || !Guid.TryParse(TenantText, out var tenant)) return false;
        var host = new NpgsqlConnectionStringBuilder(Dsn).Host;
        Assert.True(host is "localhost" or "127.0.0.1" or "::1", $"Canlı test yalnız lokal klasterdə işləyir (host={host}).");
        store = new BackupDriveCopyStore(new LocalConfig(Dsn), NullLogger<BackupDriveCopyStore>.Instance);
        scope = TenantScope.Create(tenant);
        return true;
    }

    private static async Task ResetAsync(TenantScope scope)
    {
        await using var conn = new NpgsqlConnection(Dsn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.backup_records SET drive_file_id = NULL, drive_connection_id = NULL, drive_uploaded_at = NULL,
                   drive_last_error = NULL, drive_attempts = 0, drive_claimed_at = NULL, drive_claimed_by = NULL
             WHERE tenant_id = @t;
            UPDATE kompasos.backup_settings SET drive_copy_enabled = false, drive_copy_since = NULL WHERE tenant_id = @t;", conn);
        cmd.Parameters.AddWithValue("@t", scope.TenantId);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class LocalConfig : IConfigManager
    {
        private readonly KompasConfig _c;
        public LocalConfig(string dsn) => _c = new KompasConfig(dsn, null, null, null, null, "live-drive-test");
        public bool Exists => false;
        public string ConfigFilePath => "(lokal canlı test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<KompasConfig?>(_c);
    }
}
