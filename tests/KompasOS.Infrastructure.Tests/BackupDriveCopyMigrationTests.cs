using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// 028 — Drive-a ikinci nüsxənin sütunları. Fayl idempotent olmalıdır (runner təkrar çağırışı
/// reyestrlə atlayır, amma operator faylı əl ilə də işlədə bilər) və tətbiq rolu sütunları
/// YENİLƏYƏ bilməlidir — baza sxemi `backup_records`-a yalnız SELECT/INSERT/DELETE verir.
/// </summary>
public sealed class BackupDriveCopyMigrationTests
{
    private static string Sql() => File.ReadAllText(Path.Combine(RepoRoot(), "installer", "migrations", "028-backup-drive-copy.sql"));

    [Theory]
    [InlineData("drive_copy_enabled")]
    [InlineData("drive_copy_since")]
    [InlineData("drive_file_id")]
    [InlineData("drive_connection_id")]
    [InlineData("drive_uploaded_at")]
    [InlineData("drive_last_error")]
    [InlineData("drive_attempts")]
    [InlineData("drive_claimed_at")]
    [InlineData("drive_claimed_by")]
    public void Every_column_is_added_idempotently(string column) =>
        Assert.Contains($"ADD COLUMN IF NOT EXISTS {column}", Sql(), StringComparison.Ordinal);

    [Fact]
    public void The_app_role_may_update_backup_records() =>
        Assert.Contains("GRANT UPDATE ON kompasos.backup_records TO kompasos_app", Sql(), StringComparison.Ordinal);

    [Fact]
    public void Encoding_is_the_first_statement() =>
        Assert.StartsWith("-- UTF-8.", Sql(), StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
