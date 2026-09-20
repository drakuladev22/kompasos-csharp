using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// CANLI BAZA — FİLİAL DANIŞIĞININ REAL DUMAN TESTİ (smoke).
///
/// <para>
/// <b>Niyə metadata oxumaq KİFAYƏT DEYİL:</b> <c>--dump-schema</c> sxem lüğətini oxuyub
/// «sütun siyahıda yoxdur» deyir — bu, NƏTİCƏ ÇIXARMAQDIR. Bu test isə PRODUKSİYA kodunun
/// ÖZÜNÜ (<see cref="SupabaseSupportTicketRepository.FindOpenBranchTicketAsync"/>) canlı
/// bazaya buraxır: modul işləyirsə sorğu icra olunur, işləmirsə Postgres
/// <c>42703 undefined_column</c> atır. Cavabı sxem lüğəti yox, İCRA verir.
/// </para>
///
/// <para>
/// <b>Niyə AÇIQ opt-in (<c>KOMPASOS_LIVE_SMOKE=1</c>), niyə sadəcə config-in mövcudluğu yox:</b>
/// canlı config hər developer maşınında var və ONUN göstərdiyi baza çox vaxt REAL müştəri
/// bazasıdır. Test yalnız oxusa da, adi <c>dotnet test</c> qaçışının xəbərsiz şəkildə uzaq
/// bazaya qoşulması gözlənilməz davranışdır. Bayraq olmadan test erkən <c>return</c> edir —
/// layihənin mövcud naxışı (<c>SupabaseFineRepositoryTests</c>): nəticə «Passed» görünür,
/// baseline yaşıl say dəyişmir.
/// </para>
///
/// <para>
/// DSN heç yerə yazılmır və loga düşmür: config <see cref="ConfigManager"/> ilə tətbiqin
/// ÖZÜ kimi açılır (v2-də açar DPAPI-dəndir), sirr prosesdən kənara çıxmır.
/// </para>
///
/// <para><b>Test YALNIZ OXUYUR</b> — DDL icra etmir, sətir yazmır.</para>
/// </summary>
[Trait("Requires", "LiveConfig")]
public sealed class LiveBranchChatSmokeTests
{
    private readonly ITestOutputHelper _out;

    public LiveBranchChatSmokeTests(ITestOutputHelper output) => _out = output;

    private static bool Enabled =>
        Environment.GetEnvironmentVariable("KOMPASOS_LIVE_SMOKE") == "1" && File.Exists(ConfigPath);

    private static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "KompasOS", "kompasos.config");

    /// <summary>
    /// Tətbiqin <c>App.GetMachineKey()</c>-i ilə EYNİ formula — v2 (DPAPI) faylında yalnız
    /// köhnə v1 qalığını köçürmək üçün lazımdır, lakin forma eyni olmalıdır.
    /// </summary>
    private static string MachineKey()
    {
        var dev = Environment.GetEnvironmentVariable("KOMPASOS_DEV_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(dev)) return $"kompasos::dev::{dev}";

        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Cryptography");
        var guid = key?.GetValue("MachineGuid") as string;
        return string.IsNullOrEmpty(guid) ? "kompasos::unknown" : $"kompasos::{guid}";
    }

    private async Task<ConfigManager?> OpenConfigAsync()
    {
        var mgr = new ConfigManager(ConfigPath, MachineKey());
        var cfg = await mgr.LoadAsync();
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
        {
            _out.WriteLine("Config açılmadı və ya PostgresDsn boşdur.");
            return null;
        }

        return mgr;
    }

    /// <summary>
    /// 009 — filial sütunları: produksiya sorğusu canlı bazada İCRA OLUNURMU.
    /// </summary>
    [Fact]
    public async Task Filial_danisigi_canli_bazada_HEQIQETEN_isleyir()
    {
        if (!Enabled) return;

        var cfgMgr = await OpenConfigAsync();
        if (cfgMgr is null) return;

        var repo = new SupabaseSupportTicketRepository(
            cfgMgr, NullLogger<SupabaseSupportTicketRepository>.Instance);

        // Uydurma id-lər QƏSDƏNDİR: sorğu sətir tapmamalıdır (`null`). Yoxlanılan şey
        // NƏTİCƏ deyil, sorğunun İCRA OLUNA BİLMƏSİdir.
        try
        {
            var found = await repo.FindOpenBranchTicketAsync(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

            _out.WriteLine($"OK — sorğu icra olundu, nəticə: {found?.ToString() ?? "null (gözlənilən)"}");
            Assert.Null(found);
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == "42703")
        {
            _out.WriteLine($"Postgres 42703: {ex.MessageText}");
            Assert.Fail(
                "FİLİAL DANIŞIĞI CANLI BAZADA İŞLƏMİR — `from_store_id`/`to_store_id` sütunları yoxdur. "
                + "009-support-branch-channel.sql tətbiq olunmayıb. "
                + $"Postgres: {ex.MessageText}");
        }
        catch (NotSupportedException ex)
        {
            Assert.Fail($"support_tickets / support_messages cədvəlləri yoxdur: {ex.Message}");
        }
    }

    /// <summary>
    /// TEXNİKİ DƏSTƏK — 009-dan ASILI DEYİL, ona görə işləməlidir.
    ///
    /// <para>
    /// Bu test «hansı hissə ölüdür» sualını dəqiqləşdirir: filial danışığı sınsa da, adi
    /// dəstək qutusu ayaqda qalmalıdır. Hər ikisi eyni cədvəldədir (<c>support_tickets</c>),
    /// lakin texniki kanal 009-un əlavə etdiyi enum dəyərinə və sütunlara toxunmur.
    /// Bu ayrımı TƏXMİN etmək olmaz — iki kanal eyni sorğu şablonunu paylaşsaydı, texniki
    /// kanal da sınardı. Cavabı icra verir.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Texniki_destek_canli_bazada_ISLEYIR()
    {
        if (!Enabled) return;

        var cfgMgr = await OpenConfigAsync();
        if (cfgMgr is null) return;

        var repo = new SupabaseSupportTicketRepository(
            cfgMgr, NullLogger<SupabaseSupportTicketRepository>.Instance);

        var found = await repo.FindOpenTicketAsync(
            Guid.NewGuid(), KompasOS.Core.Domain.Support.SupportChannel.Technical, Guid.NewGuid());

        _out.WriteLine($"OK — texniki kanal sorğusu icra olundu, nəticə: {found?.ToString() ?? "null (gözlənilən)"}");
        Assert.Null(found);
    }

    /// <summary>
    /// SÖHBƏT ARXİVİ — 009-un <c>is_deleted</c> / <c>sender_store_id</c> sütunlarından asılıdır.
    /// <para>
    /// Arxiv ayrıca ekrandır və ayrıca mənbədən (<see cref="SupabaseChatArchiveSource"/>)
    /// oxuyur, ona görə filial danışığından MÜSTƏQİL sınır və müstəqil yoxlanılmalıdır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Sohbet_arxivi_canli_bazada_ISLEYIR()
    {
        if (!Enabled) return;

        var cfgMgr = await OpenConfigAsync();
        if (cfgMgr is null) return;

        var archive = new SupabaseChatArchiveSource(
            cfgMgr, NullLogger<SupabaseChatArchiveSource>.Instance);

        try
        {
            var rows = await archive.ListAsync(
                KompasOS.Core.Domain.Auth.TenantScope.Create(Guid.NewGuid()),
                new KompasOS.Core.UseCases.ChatArchiveFilter());

            _out.WriteLine($"OK — arxiv sorğusu icra olundu, sətir: {rows.Count}");
        }
        catch (Npgsql.PostgresException ex)
        {
            _out.WriteLine($"Postgres {ex.SqlState}: {ex.MessageText}");
            Assert.Fail(
                $"SÖHBƏT ARXİVİ CANLI BAZADA İŞLƏMİR — Postgres {ex.SqlState}: {ex.MessageText}. "
                + "009-support-branch-channel.sql tətbiq olunmayıb.");
        }
    }

    /// <summary>
    /// 010 — yarış qapağı: <c>uq_support_branch_open_pair</c> canlı bazada varmı.
    /// Kod tərəfindəki <see cref="SupabaseSupportTicketRepository.BranchPairUniqueIndexName"/>
    /// sabitinin DB-dəki qarşılığıdır (CLAUDE.md §5 — qayda İKİ yerdədir).
    /// </summary>
    [Fact]
    public async Task Yarish_qapagi_canli_bazada_movcuddur()
    {
        if (!Enabled) return;

        var cfgMgr = await OpenConfigAsync();
        if (cfgMgr is null) return;

        var src = await NpgsqlDataSourceProvider.For(cfgMgr).GetAsync(default);
        if (src is null) { _out.WriteLine("Bağlantı hovuzu qurulmadı."); return; }

        await using var conn = await src.OpenConnectionAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'kompasos' AND indexname = @n", conn);
        cmd.Parameters.AddWithValue("n", SupabaseSupportTicketRepository.BranchPairUniqueIndexName);

        var def = await cmd.ExecuteScalarAsync() as string;
        _out.WriteLine(def ?? "(indeks tapılmadı)");

        Assert.True(def is not null,
            $"`{SupabaseSupportTicketRepository.BranchPairUniqueIndexName}` indeksi canlı bazada YOXDUR — "
            + "010-support-branch-pair-uniqueness.sql tətbiq olunmayıb. Yarış qapağı AÇIQDIR: "
            + "iki filial eyni anda yazanda dublikat danışıq yaranır.");
    }
}
