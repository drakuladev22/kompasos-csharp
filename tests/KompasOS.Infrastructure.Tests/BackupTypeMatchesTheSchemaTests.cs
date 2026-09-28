using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Backup;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Kodun yazdığı <c>backup_type</c> dəyərləri bazanın CHECK məhdudiyyətindədir.
///
/// <para>
/// <b>Canlı yoxlama (2026-09-28):</b> kod gecə nüsxəsini <c>NIGHTLY</c> yazırdı, məhdudiyyət isə
/// yalnız <c>NIGHTLY_AUTO</c> / <c>PRE_MIGRATION</c> / <c>MANUAL</c> qəbul edir. Fayl tam yazılıb
/// yoxlanılırdı, qeyd isə <c>23514</c> ilə düşürdü — nüsxə heç vaxt «uğurlu» sayılmırdı və gecə
/// işçisi hər turda yenisini alırdı. Vahid testlər bunu görmədi, çünki onlar SQL-i bazaya
/// göndərmir; bu test kodu miqrasiyadakı siyahı ilə birbaşa tutuşdurur.
/// </para>
/// </summary>
public class BackupTypeMatchesTheSchemaTests
{
    private static string[] AllowedBySchema()
    {
        var sql = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "installer", "migrations", "00-base-schema.sql"));
        var check = Regex.Match(sql,
            @"backup_records_backup_type_check CHECK \(\(backup_type = ANY \(ARRAY\[(?<list>[^\]]+)\]\)\)\)");
        Assert.True(check.Success, "backup_records_backup_type_check baza sxemində tapılmadı");
        return Regex.Matches(check.Groups["list"].Value, @"'(?<v>[A-Z_]+)'::text")
            .Select(m => m.Groups["v"].Value).ToArray();
    }

    [Fact]
    public void Every_type_the_engine_writes_is_accepted_by_the_database()
    {
        var allowed = AllowedBySchema();
        foreach (var type in Enum.GetValues<BackupType>())
            Assert.Contains(SupabaseBackupCatalog.BackupTypeToDb(type), allowed);
    }

    [Fact]
    public void Every_type_the_database_allows_can_be_listed()
    {
        // Oxuma tərəfi də sınmamalıdır: naməlum dəyər nüsxə siyahısını bütövlükdə çökdürür.
        foreach (var value in AllowedBySchema())
            Assert.Equal(value, SupabaseBackupCatalog.BackupTypeToDb(SupabaseBackupCatalog.BackupTypeFromDb(value)));
    }

    [Fact]
    public void The_old_nightly_spelling_is_still_read()
    {
        Assert.Equal(BackupType.Nightly, SupabaseBackupCatalog.BackupTypeFromDb("NIGHTLY"));
        Assert.Equal("NIGHTLY_AUTO", SupabaseBackupCatalog.BackupTypeToDb(BackupType.Nightly));
    }

    [Fact]
    public void No_later_migration_redefines_the_constraint()
    {
        // Sonrakı miqrasiya siyahını dəyişsəydi, bu test köhnə siyahı ilə «yaşıl» qalardı.
        var later = Directory.GetFiles(Path.Combine(TestPaths.RepoRoot, "installer", "migrations"), "*.sql")
            .Where(f => !f.EndsWith("00-base-schema.sql", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("backup_type_check", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();
        Assert.Empty(later);
    }

    [Fact]
    public void Stale_partial_files_are_removed_and_finished_backups_are_kept()
    {
        var dir = Directory.CreateTempSubdirectory("kompasos-partial-");
        try
        {
            var partial = Path.Combine(dir.FullName, "kompasos-20260927-200137-nightly.kbak.partial");
            var finished = Path.Combine(dir.FullName, "kompasos-20260927-200055-nightly.kbak");
            File.WriteAllBytes(partial, Array.Empty<byte>());
            File.WriteAllBytes(finished, new byte[] { 1, 2, 3 });

            var service = new TenantBackupService(new NoConfig(), new NoClock(), NullLogger<TenantBackupService>.Instance);
            service.RemoveStalePartials(dir.FullName);

            Assert.False(File.Exists(partial));
            Assert.True(File.Exists(finished));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private sealed class NoConfig : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);
    }

    private sealed class NoClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((DateTimeOffset.UnixEpoch, TimeTrustLevel.ServerVerified));
    }
}
