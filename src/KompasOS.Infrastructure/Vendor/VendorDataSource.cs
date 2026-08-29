using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// Vendor mərkəzi Postgres/Supabase üçün lazy <see cref="NpgsqlDataSource"/> qapısı.
/// <para>
/// <b>Niyə tenant DSN-dən AYRI konteyner:</b> tenant <c>IConfigManager</c>-in içindəki DSN müştəri
/// Postgres-inə gedir. Vendor DB-si müstəqil host-dur — SPEC bölmə 8-in şəffaflıq təməli budur.
/// Bir qapıya birləşdirmək «müştəri accidentally vendor DB-yə yazır» riskini yaradır.
/// </para>
/// <para>
/// <b>DSN mənbələri (öncəlik sırası):</b>
/// (1) <c>VENDOR_DB_DSN</c> mühit dəyişəni (CI/local dev üçün ən sadə);
/// (2) <c>%PROGRAMDATA%\KompasOS\vendor.dsn</c> — DPAPI-ilə qorunmuş fayl (istehsal).
/// Heç biri yoxdursa <see cref="InvalidOperationException"/> — SÜKUTLA in-memory-yə düşmək
/// kill-switch mexanizmini zərərsizləşdirərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VendorDataSource : IAsyncDisposable
{
    public const string DsnEnvVar = "VENDOR_DB_DSN";
    public const string DsnFileName = "vendor.dsn";

    private readonly ILogger<VendorDataSource> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NpgsqlDataSource? _source;

    public VendorDataSource(ILogger<VendorDataSource> log) => _log = log;

    public async Task<NpgsqlDataSource> GetAsync(CancellationToken ct = default)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var dsn = ResolveDsn();
            if (string.IsNullOrWhiteSpace(dsn))
                throw new InvalidOperationException(
                    $"Vendor DB DSN tapılmadı — nə {DsnEnvVar} mühit dəyişəni, nə də " +
                    $"%PROGRAMDATA%\\KompasOS\\{DsnFileName} DPAPI faylı mövcuddur. " +
                    "Vendor DB provisioning tamamlanmalıdır (SPEC bölmə 8).");
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(dsn));
            _log.LogInformation("Vendor DB data source hazırlandı.");
            return _source;
        }
        finally { _gate.Release(); }
    }

    private static string? ResolveDsn()
    {
        var env = Environment.GetEnvironmentVariable(DsnEnvVar);
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var path = Path.Combine(programData, "KompasOS", DsnFileName);
        if (!File.Exists(path)) return null;

        // Fayl DPAPI-ilə wrap olunmuş UTF-8 DSN-idir. Plain-text saxlansaydı vendor DB
        // parolu backup-lara sızardı.
        var wrapped = File.ReadAllBytes(path);
        var plain = ProtectedData.Unprotect(wrapped, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
        return System.Text.Encoding.UTF8.GetString(plain).Trim();
    }

    public async ValueTask DisposeAsync()
    {
        if (_source is not null) await _source.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
