using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using KompasOS.Infrastructure.Backup;
using Xunit;
using Xunit.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// CANLI nüsxə faylında HƏR sətir həmin şirkətindir — faylın özündən sübut.
///
/// <para>
/// <b>Niyə lazımdır:</b> ixrac iki qatla süzülür (SQL-də <c>tenant_id</c> süzgəci + RLS), vahid
/// testlər isə SQL-in FORMASINI yoxlayır. Formanın doğru olması canlı bazada nəticənin doğru
/// olması demək deyil — məsələn valideyn üzərindən süzülən uşaq cədvəldə səhv FK seçilsə,
/// başqa şirkətin sətri fayla düşər və bərpa zamanı şirkətlərarası sızma olardı.
/// </para>
///
/// <para>
/// <b>Necə yoxlayır:</b> birbaşa cədvəldə hər sətrin <c>tenant_id</c>-si bu şirkətindir;
/// valideyn üzərindən süzülən cədvəldə hər istinad EYNİ fayldakı valideyn açarları arasındadır
/// (başqa şirkətin uşaq sətri olsaydı, valideyni bu faylda olmazdı). Üstəlik hər cədvəlin
/// sətir sayı manifestlə üst-üstə düşməlidir.
/// </para>
///
/// <para>
/// <b>Açıq opt-in:</b> <c>KOMPASOS_LIVE_BACKUP_FILE</c>, <c>_PASSWORD</c>, <c>_TENANT</c> verilməsə
/// test erkən qayıdır (layihənin <c>LiveBranchChatSmokeTests</c> naxışı). Şifrə heç yerə
/// yazılmır; çıxışda yalnız cədvəl adları və saylar var — sətir məzmunu çap olunmur.
/// </para>
/// </summary>
public class LiveBackupIsolationTests
{
    private readonly ITestOutputHelper _out;

    public LiveBackupIsolationTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Every_row_in_a_live_backup_belongs_to_its_company()
    {
        var path = Environment.GetEnvironmentVariable("KOMPASOS_LIVE_BACKUP_FILE");
        var password = Environment.GetEnvironmentVariable("KOMPASOS_LIVE_BACKUP_PASSWORD");
        var tenantText = Environment.GetEnvironmentVariable("KOMPASOS_LIVE_BACKUP_TENANT");
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(password)
            || !Guid.TryParse(tenantText, out var tenant))
        {
            _out.WriteLine("Atlandı: KOMPASOS_LIVE_BACKUP_FILE/_PASSWORD/_TENANT verilməyib.");
            return;
        }

        var entries = ReadEntries(path, password, out var headerTenant);
        Assert.Equal(tenant, headerTenant);

        var manifest = JsonSerializer.Deserialize<BackupManifest>(entries["manifest.json"])!;
        Assert.Equal(tenant, manifest.TenantId);

        var tenantText36 = tenant.ToString("D");
        var findings = new List<string>();
        int direct = 0, throughParent = 0;
        long rows = 0;

        foreach (var table in manifest.Tables)
        {
            var records = ParseCsv(Encoding.UTF8.GetString(entries[table.Entry]));
            var header = records[0];
            var data = records.Skip(1).ToList();
            rows += data.Count;
            if (data.Count != table.Rows)
                findings.Add($"{table.Name}: faylda {data.Count} sətir, manifestdə {table.Rows}");

            if (table.Filter == "tenant_id")
            {
                direct++;
                var idx = Array.IndexOf(header, "tenant_id");
                if (idx < 0) { findings.Add($"{table.Name}: tenant_id sütunu yoxdur"); continue; }
                var foreign = data.Count(r => !string.Equals(r[idx], tenantText36, StringComparison.OrdinalIgnoreCase));
                if (foreign > 0) findings.Add($"{table.Name}: başqa şirkətin {foreign} sətri");
                continue;
            }

            // «owner_col -> parent.parent_col»
            throughParent++;
            var parts = table.Filter.Split(" -> ", StringSplitOptions.TrimEntries);
            var ownerColumn = parts[0];
            var parentTable = parts[1][..parts[1].LastIndexOf('.')];
            var parentColumn = parts[1][(parts[1].LastIndexOf('.') + 1)..];

            var parent = manifest.Tables.FirstOrDefault(t => t.Name == parentTable);
            if (parent is null) { findings.Add($"{table.Name}: valideyn {parentTable} faylda yoxdur"); continue; }
            var parentRecords = ParseCsv(Encoding.UTF8.GetString(entries[parent.Entry]));
            var pIdx = Array.IndexOf(parentRecords[0], parentColumn);
            var keys = parentRecords.Skip(1).Select(r => r[pIdx]).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var oIdx = Array.IndexOf(header, ownerColumn);
            var orphans = data.Count(r => r[oIdx] is null || !keys.Contains(r[oIdx]!));
            if (orphans > 0) findings.Add($"{table.Name}: valideyni ({parentTable}) bu faylda olmayan {orphans} sətir");
        }

        _out.WriteLine($"Şirkət {tenant}: {manifest.Tables.Count} cədvəl ({direct} tenant_id ilə, " +
                       $"{throughParent} valideyn üzərindən), {rows} sətir, qlobal xaric: {manifest.ExcludedGlobalTables.Count}.");
        foreach (var f in findings) _out.WriteLine("TAPINTI: " + f);
        Assert.Empty(findings);
    }

    /// <summary>Fayl → başlıq → gizli açar (bərpa şifrəsi) → məlumat açarı → şifrəli parçalar → Brotli → konteyner.</summary>
    private static Dictionary<string, byte[]> ReadEntries(string path, string password, out Guid headerTenant)
    {
        using var file = File.OpenRead(path);
        var (header, headerHash) = BackupFileFormat.ReadHeader(file);
        headerTenant = header.TenantId;

        byte[] dataKey;
        using (var rsa = BackupKeyring.OpenPrivateKey(header.PrivateKey, password))
            dataKey = BackupKeyring.UnwrapDataKey(rsa, Convert.FromBase64String(header.WrappedDataKey));

        using var decrypt = new ChunkDecryptingStream(
            file, dataKey, headerHash, Convert.FromBase64String(header.NoncePrefix), header.ChunkSize);
        using var brotli = new BrotliStream(decrypt, CompressionMode.Decompress);
        var reader = new BackupContainerReader(brotli);
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        while (reader.NextEntry() is { } entry)
        {
            using var ms = new MemoryStream();
            entry.Content.CopyTo(ms);
            entries[entry.Name] = ms.ToArray();
        }
        return entries;
    }

    /// <summary>
    /// PostgreSQL <c>COPY … CSV</c> çıxışı: dırnaqlı sahədə <c>""</c> = dırnaq, sahə daxilində
    /// vergül/sətir sonu ola bilər; dırnaqsız boş sahə = NULL.
    /// </summary>
    private static List<string?[]> ParseCsv(string text)
    {
        var rows = new List<string?[]>();
        var fields = new List<string?>();
        var sb = new StringBuilder();
        bool inQuotes = false, quoted = false;

        string? TakeField()
        {
            var value = quoted || sb.Length > 0 ? sb.ToString() : null;
            sb.Clear();
            quoted = false;
            return value;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
                continue;
            }

            switch (c)
            {
                case '"': inQuotes = true; quoted = true; break;
                case ',': fields.Add(TakeField()); break;
                case '\r': break;
                case '\n': fields.Add(TakeField()); rows.Add(fields.ToArray()); fields.Clear(); break;
                default: sb.Append(c); break;
            }
        }
        if (sb.Length > 0 || quoted || fields.Count > 0) { fields.Add(TakeField()); rows.Add(fields.ToArray()); }
        return rows;
    }
}
