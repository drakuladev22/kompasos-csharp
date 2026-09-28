using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// KPI xalları və hədiyyələr — produksiya SQL-i canlı bazada QURULURMU (2026-09-28).
///
/// <para>
/// <b>Niyə:</b> sətir sabitləri SQL-in düzgünlüyünü sübut etmir — enum cast-ları
/// (<c>::kompasos.redemption_status</c>), verilən-dəyişdirən CTE, <c>FOR UPDATE</c> və sütun
/// adlarını yalnız Postgres deyə bilər. Opt-in: <c>KOMPASOS_LIVE_SMOKE=1</c> + maşın config-i
/// (<see cref="LiveBranchChatSmokeTests"/> ilə eyni qapı).
/// </para>
///
/// <para>
/// <b>Heç nə yazılmır və heç kimin məlumatı oxunmur:</b> hər sorğu TƏSADÜFİ (mövcud olmayan)
/// şirkət kimliyi ilə işləyir — RLS və <c>tenant_id</c> süzgəci boş nəticə verir. Yazı ifadələri
/// (<c>INSERT</c>/<c>UPDATE</c>) yalnız serverdə HAZIRLANIR (<c>Prepare</c> — Parse + Describe),
/// icra olunmur, üstəlik geri qaytarılan tranzaksiyadadır.
/// </para>
/// </summary>
public sealed class LiveKpiRewardsSqlSmokeTests
{
    private readonly ITestOutputHelper _out;

    public LiveKpiRewardsSqlSmokeTests(ITestOutputHelper output) => _out = output;

    private static bool Enabled =>
        Environment.GetEnvironmentVariable("KOMPASOS_LIVE_SMOKE") == "1" && File.Exists(ConfigPath);

    private static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "KompasOS", "kompasos.config");

    private static string MachineKey()
    {
        var dev = Environment.GetEnvironmentVariable("KOMPASOS_DEV_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(dev)) return $"kompasos::dev::{dev}";
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        var guid = key?.GetValue("MachineGuid") as string;
        return string.IsNullOrEmpty(guid) ? "kompasos::unknown" : $"kompasos::{guid}";
    }

    [Fact]
    public async Task Kpi_ve_hediyye_sorgulari_canli_bazada_qurulur()
    {
        if (!Enabled) return;

        var cfg = new ConfigManager(ConfigPath, MachineKey());
        var loaded = await cfg.LoadAsync();
        if (loaded is null || string.IsNullOrWhiteSpace(loaded.PostgresDsn)) return;

        // Mövcud olmayan şirkət — sorğular icra olunur, heç bir real sətrə toxunmur.
        var scope = TenantScope.Create(Guid.NewGuid());
        var month = new DateOnly(2026, 8, 1);

        var catalog = new SupabaseRewardCatalogRepository(cfg);
        Assert.Empty(await catalog.ListAsync(scope, includeInactive: true));
        Assert.Null(await catalog.GetAsync(scope, Guid.NewGuid()));
        _out.WriteLine("rewards: OK");

        var redemptions = new SupabaseRewardRedemptionRepository(cfg);
        Assert.Empty(await redemptions.ListOpenAsync(scope, 10));
        Assert.Empty(await redemptions.ListForEmployeeAsync(scope, Guid.NewGuid(), 10));
        Assert.Null(await redemptions.GetAsync(scope, Guid.NewGuid()));
        Assert.Equal(0, await redemptions.AvailablePointsAsync(scope, Guid.NewGuid()));
        _out.WriteLine("reward_redemptions (oxu): OK");

        // Kilid + FOR UPDATE real icra olunur; hədiyyə tapılmır → heç nə yazılmadan geri qayıdır.
        var fakeReward = new Reward(Guid.NewGuid(), scope.TenantId, "Smoke", 1, null, true, DateTimeOffset.UtcNow);
        var outcome = await redemptions.TryInsertAsync(scope,
            RewardRedemption.Request(Guid.NewGuid(), fakeReward, Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Equal(RedemptionInsertOutcome.Unavailable, outcome);
        _out.WriteLine("reward_redemptions (atomik sorğu yolu): OK");

        var monthly = new SupabaseMonthlySalesPointsSource(cfg);
        var snapshot = await monthly.ListAsync(scope, month);
        Assert.Empty(snapshot.Rows);
        // Gözlənilən «artıq verilmiş» 1-dir, bazada 0 — şərt tutmur, INSERT-ə çatmır.
        Assert.False(await monthly.TryAwardAsync(scope, Guid.NewGuid(), month, 1, 1,
            KompasOS.Core.Domain.SalesPoints.MonthlySalesPoints.ReasonPrefix(month) + " smoke"));
        _out.WriteLine("sales_transactions + points_ledger (aylıq): OK");

        var points = new SupabasePointsEntryRepository(cfg, NullLogger<SupabasePointsEntryRepository>.Instance);
        var card = await points.GetCardSummaryAsync(scope, Guid.NewGuid(), month, month);
        Assert.Equal(0, card.AvailablePoints);
        Assert.Empty(await points.ListForEmployeeAsync(scope, Guid.NewGuid(), month, 10));
        _out.WriteLine("xal kartı (kumulyativ): OK");

        // Yazı ifadələri — yalnız HAZIRLANIR.
        var src = await NpgsqlDataSourceProvider.For(cfg).GetAsync(default);
        Assert.NotNull(src);
        await using var conn = await src!.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        foreach (var (name, sql, parameters) in DmlStatements())
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            foreach (var (p, type) in parameters) cmd.Parameters.Add(p, type);
            await cmd.PrepareAsync();
            _out.WriteLine($"{name}: hazırlandı");
        }
        await tx.RollbackAsync();
    }

    private static IEnumerable<(string Name, string Sql, (string, NpgsqlTypes.NpgsqlDbType)[] Parameters)> DmlStatements()
    {
        const NpgsqlTypes.NpgsqlDbType Uuid = NpgsqlTypes.NpgsqlDbType.Uuid;
        const NpgsqlTypes.NpgsqlDbType Text = NpgsqlTypes.NpgsqlDbType.Text;
        const NpgsqlTypes.NpgsqlDbType Int = NpgsqlTypes.NpgsqlDbType.Integer;
        const NpgsqlTypes.NpgsqlDbType Bool = NpgsqlTypes.NpgsqlDbType.Boolean;
        const NpgsqlTypes.NpgsqlDbType Ts = NpgsqlTypes.NpgsqlDbType.TimestampTz;
        const NpgsqlTypes.NpgsqlDbType Date = NpgsqlTypes.NpgsqlDbType.Date;

        yield return ("rewards upsert", SupabaseRewardCatalogRepository.UpsertSql, new[]
            { ("@id", Uuid), ("@tenant", Uuid), ("@name", Text), ("@cost", Int), ("@stock", Int), ("@active", Bool) });
        yield return ("stok azalt", SupabaseRewardRedemptionRepository.TakeStockSql, new[]
            { ("@reward", Uuid), ("@tenant", Uuid) });
        yield return ("sorğu insert", SupabaseRewardRedemptionRepository.InsertSql, new[]
            { ("@id", Uuid), ("@tenant", Uuid), ("@reward", Uuid), ("@employee", Uuid), ("@points", Int), ("@name", Text) });
        yield return ("qərar + stok bərpası", SupabaseRewardRedemptionRepository.DecideSql, new[]
            {
                ("@id", Uuid), ("@tenant", Uuid), ("@status", Text), ("@expected", Text), ("@by", Uuid),
                ("@decidedAt", Ts), ("@note", Text), ("@fulfilledAt", Ts), ("@restock", Bool),
            });
        yield return ("aylıq xal insert", SupabaseMonthlySalesPointsSource.InsertSql, new[]
            { ("@tenant", Uuid), ("@employee", Uuid), ("@points", Int), ("@reason", Text), ("@from", Date) });
    }
}
