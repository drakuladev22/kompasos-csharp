using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// «Yalnız bu şirkət» nüsxəsinin cədvəl planı — sxemdən CANLI kəşf olunur.
///
/// <para>
/// <b>Üç növ cədvəl</b> (2026-09-27 sxemində: 95 + 9 + 6):
/// <list type="bullet">
///   <item><b>Birbaşa</b> — <c>tenant_id</c> sütunu var: <c>WHERE tenant_id = şirkət</c>.</item>
///   <item><b>Valideyn üzərindən</b> — <c>tenant_id</c> yoxdur, amma birbaşa cədvələ
///   NOT NULL xarici açarı var (<c>support_messages → support_tickets</c>):
///   <c>WHERE açar IN (valideynin bu şirkətə aid açarları)</c>.</item>
///   <item><b>Qlobal</b> — heç biri yoxdur (icazə kataloqu, miqrasiya reyestri): nüsxəyə
///   DÜŞMÜR. Onlar sxemin/quraşdırmanın hissəsidir, şirkətin məlumatı deyil — və başqa
///   şirkətlərlə ortaqdır.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə sabit siyahı deyil, kəşf:</b> hər yeni miqrasiya yeni cədvəl gətirir. Siyahı koda
/// yazılsaydı, unudulan cədvəl nüsxəyə sükutla düşməzdi və bu, yalnız bərpa günü üzə çıxardı.
/// Kəşf edilən plan manifestə yazılır — nəyin daxil, nəyin xaric olduğu faylın özündə görünür.
/// </para>
///
/// <para>
/// <b>SQL təhlükəsizliyi (CLAUDE.md §4):</b> cədvəl/sütun adları YALNIZ <c>pg_catalog</c>-dan
/// gələn sabit siyahıdandır və <see cref="QuoteIdent"/> ilə dırnaqlanır; şirkət ID-si
/// <see cref="Guid"/> tipindən formatlanır (<c>COPY</c> parametr qəbul etmir). İstifadəçi mətni
/// SQL-ə DÜŞMÜR.
/// </para>
/// </summary>
public sealed record TenantTablePlan(IReadOnlyList<TableExport> Included, IReadOnlyList<string> ExcludedGlobal)
{
    internal const string TablesSql = @"
        SELECT c.relname,
               EXISTS (SELECT 1 FROM pg_attribute a
                        WHERE a.attrelid = c.oid AND a.attname = 'tenant_id'
                          AND a.attnum > 0 AND NOT a.attisdropped) AS has_tenant
          FROM pg_class c
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'kompasos' AND c.relkind IN ('r', 'p')
           AND NOT c.relispartition
         ORDER BY c.relname";

    internal const string ColumnsSql = @"
        SELECT c.relname, a.attname
          FROM pg_attribute a
          JOIN pg_class c ON c.oid = a.attrelid
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'kompasos' AND c.relkind IN ('r', 'p')
           AND a.attnum > 0 AND NOT a.attisdropped
           AND a.attgenerated = ''
         ORDER BY c.relname, a.attnum";

    /// <summary>Tək sütunlu, NOT NULL xarici açarlar (uşaq → valideyn).</summary>
    internal const string ForeignKeysSql = @"
        SELECT cl.relname, att.attname, pcl.relname, patt.attname
          FROM pg_constraint co
          JOIN pg_class cl ON cl.oid = co.conrelid
          JOIN pg_namespace ns ON ns.oid = cl.relnamespace
          JOIN pg_class pcl ON pcl.oid = co.confrelid
          JOIN pg_namespace pns ON pns.oid = pcl.relnamespace
          JOIN pg_attribute att ON att.attrelid = co.conrelid AND att.attnum = co.conkey[1]
          JOIN pg_attribute patt ON patt.attrelid = co.confrelid AND patt.attnum = co.confkey[1]
         WHERE co.contype = 'f'
           AND ns.nspname = 'kompasos' AND pns.nspname = 'kompasos'
           AND array_length(co.conkey, 1) = 1
           AND att.attnotnull
         ORDER BY cl.relname, att.attname";

    public static async Task<TenantTablePlan> DiscoverAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var hasTenant = new Dictionary<string, bool>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand(TablesSql, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) hasTenant[r.GetString(0)] = r.GetBoolean(1);

        var columns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand(ColumnsSql, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!columns.TryGetValue(r.GetString(0), out var list)) columns[r.GetString(0)] = list = new List<string>();
                list.Add(r.GetString(1));
            }

        var fks = new List<(string Child, string Column, string Parent, string ParentColumn)>();
        await using (var cmd = new NpgsqlCommand(ForeignKeysSql, conn, tx))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                fks.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));

        return Build(hasTenant, columns, fks);
    }

    /// <summary>Kəşf nəticəsindən plan — saf funksiya, test üçün ayrılıb.</summary>
    internal static TenantTablePlan Build(
        IReadOnlyDictionary<string, bool> hasTenant,
        IReadOnlyDictionary<string, List<string>> columns,
        IReadOnlyList<(string Child, string Column, string Parent, string ParentColumn)> foreignKeys)
    {
        var included = new List<TableExport>();
        var excluded = new List<string>();

        foreach (var (table, direct) in hasTenant.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var cols = columns.TryGetValue(table, out var c) ? c : new List<string>();
            if (direct)
            {
                included.Add(new TableExport(table, cols, OwnerFilter.Direct, null, null, null));
                continue;
            }

            // Valideyn üzərindən: ilk (ada görə) NOT NULL açar birbaşa cədvələ. Deterministik
            // seçim — eyni sxem həmişə eyni planı verir, manifest müqayisə oluna bilir.
            var owner = foreignKeys
                .Where(f => f.Child == table && hasTenant.TryGetValue(f.Parent, out var p) && p)
                .OrderBy(f => f.Column, StringComparer.Ordinal)
                .FirstOrDefault();
            if (owner.Child is null)
            {
                excluded.Add(table);
                continue;
            }
            included.Add(new TableExport(table, cols, OwnerFilter.ThroughParent, owner.Column, owner.Parent, owner.ParentColumn));
        }

        return new TenantTablePlan(included, excluded);
    }

    /// <summary>İdentifikatoru dırnaqlayır (daxili dırnaq ikiqat).</summary>
    internal static string QuoteIdent(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

public enum OwnerFilter
{
    Direct = 0,
    ThroughParent = 1,
}

/// <summary>Bir cədvəlin ixracı.</summary>
public sealed record TableExport(
    string Table,
    IReadOnlyList<string> Columns,
    OwnerFilter Filter,
    string? OwnerColumn,
    string? ParentTable,
    string? ParentColumn)
{
    /// <summary>Konteynerdəki yazının adı.</summary>
    public string EntryName => $"tables/{Table}.csv";

    /// <summary>
    /// <c>COPY (SELECT …) TO STDOUT</c> — CSV, başlıq sətri ilə. Sütunlar ADLA sadalanır
    /// (<c>*</c> deyil): manifestdəki sütun sırası ilə fayldakı sıra həmişə eynidir.
    /// </summary>
    public string CopySql(Guid tenantId)
    {
        var q = TenantTablePlan.QuoteIdent;
        var cols = Columns.Count == 0 ? "*" : string.Join(", ", Columns.Select(q));
        var tenantLiteral = "'" + tenantId.ToString("D") + "'::uuid";
        var where = Filter == OwnerFilter.Direct
            ? $"tenant_id = {tenantLiteral}"
            : $"{q(OwnerColumn!)} IN (SELECT p.{q(ParentColumn!)} FROM kompasos.{q(ParentTable!)} p WHERE p.tenant_id = {tenantLiteral})";
        return $"COPY (SELECT {cols} FROM kompasos.{q(Table)} WHERE {where}) TO STDOUT WITH (FORMAT csv, HEADER true)";
    }
}
