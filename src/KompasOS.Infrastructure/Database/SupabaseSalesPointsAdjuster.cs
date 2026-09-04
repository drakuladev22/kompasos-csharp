using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 6 — «Şübhəli Satışlar» növbəsindən gələn xal köçürməsi
/// (<see cref="ISalesPointsAdjuster"/>) → <c>kompasos.points_ledger</c>.
/// <para>
/// <b>İKİ ADDIM, LEDGER APPEND-ONLY:</b> köhnə sahibin sətri <c>REVERSED</c> olur (SİLİNMİR),
/// yeni sahibə EYNİ dəyərdə YENİ sətir yazılır. Sətrin <c>employee_id</c>-sini dəyişmək
/// rədd edildi — köhnə sahibin artıq gördüyü balans geriyə dönüb izahsız azalardı
/// (Python <c>sales_points.transfer_for_transaction</c> ilə eyni qərar).
/// </para>
/// <para>
/// <b>Hər iki addım BİR tranzaksiyadadır:</b> ayrı-ayrı icra olunsaydı, aradakı çökmə xalı
/// HEÇ KİMDƏ olmayan (reversed, amma yenidən verilməmiş) vəziyyətdə qoyardı.
/// </para>
/// <para>
/// <b>MƏLUM BOŞLUQ — mənbə sətri yoxdursa xal YENİDƏN HESABLANMIR.</b> Python versiyası bu
/// halda <c>points_for_amount(gross_amount, currency_per_point)</c> ilə məbləğdən xal
/// hesablayır; C# domenində bu funksiyanın (və <c>PointsPeriod</c>-un) qarşılığı HƏLƏ YOXDUR.
/// Düsturu burada uydurmaq infrastruktur qatında iş qaydası yaratmaq olardı (CLAUDE.md:
/// repository iş qaydası təyin etmir) — ona görə bu halda YAZILMIR və
/// <c>POINTS_TRANSFER_NO_SOURCE_ROW</c> xəbərdarlığı log-a düşür. Bax hesabat.
/// </para>
/// </summary>
public sealed class SupabaseSalesPointsAdjuster : TenantScopedRepositoryBase, ISalesPointsAdjuster
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSalesPointsAdjuster> _log;

    public SupabaseSalesPointsAdjuster(IConfigManager config, ILogger<SupabaseSalesPointsAdjuster> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    public async Task TransferForTransactionAsync(
        Guid tenantId, Guid transactionId,
        Guid? fromEmployeeId, Guid toEmployeeId,
        Guid storeId, decimal grossAmount,
        Guid actorId, string reason,
        CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — xal köçürməsi yazıla bilmədi.");

        if (fromEmployeeId is null)
        {
            // UNASSIGNED satış — geri alınacaq sətir yoxdur, yenidən hesablama isə
            // C# domenində mövcud deyil (bax sinif başlığı).
            _log.LogWarning(
                "POINTS_TRANSFER_NO_SOURCE_EMPLOYEE tx={Tx} to={To} — mənbə işçi yoxdur, xal yazılmadı.",
                transactionId, toEmployeeId);
            return;
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        // Açıq tranzaksiya: GUC-lar `set_config(..., is_local=false)` ilə session-scoped
        // qurulub, ona görə tranzaksiya daxilində də qüvvədə qalır.
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // 1) Köhnə sahibin AKTİV sətri REVERSED olur. `delta_points` və `period_start`
        //    RETURNING ilə geri alınır — yeni sətir EYNİ dövrə və EYNİ dəyərə yazılmalıdır
        //    (dövrü yenidən hesablamaq köçürməni başqa balans dövrünə sürüşdürərdi).
        await using var reverse = new NpgsqlCommand(@"
            UPDATE kompasos.points_ledger
               SET status       = 'REVERSED'::kompasos.points_entry_status,
                   corrected_by = @actor,
                   corrected_at = now()
             WHERE source_transaction_id = @tx
               AND employee_id           = @from
               AND status = 'ACTIVE'::kompasos.points_entry_status
               AND (@t::uuid IS NULL OR tenant_id = @t)
            RETURNING delta_points, period_start", session.Connection, tx);
        reverse.Parameters.Add("@tx", NpgsqlDbType.Uuid).Value = transactionId;
        reverse.Parameters.Add("@from", NpgsqlDbType.Uuid).Value = fromEmployeeId.Value;
        reverse.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;
        AddTenant(reverse, scope);

        int movedPoints;
        DateOnly periodStart;
        await using (var r = await reverse.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await r.ReadAsync(ct).ConfigureAwait(false))
            {
                _log.LogWarning(
                    "POINTS_TRANSFER_NO_SOURCE_ROW tx={Tx} from={From} to={To} — aktiv ledger sətri " +
                    "tapılmadı, xal köçürülmədi (yenidən hesablama C# domenində yoxdur).",
                    transactionId, fromEmployeeId, toEmployeeId);
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return;
            }
            movedPoints = r.GetInt32(0);
            periodStart = r.GetFieldValue<DateOnly>(1);
        }

        // 2) Yeni sahibə eyni dəyərdə sətir. `delta_points > 0` invariantı domendədir
        //    (`PointsEntry` müsbət tələb edir) — mənbə sətri sıfır/mənfidirsə yeni sətir
        //    yazmaq ledger-i mənasız sətirlə doldurardı, ona görə geri alma qüvvədə qalır
        //    (əsas nəticə: xal ARTIQ köhnə sahibdə deyil) və yazma atlanır.
        if (movedPoints <= 0)
        {
            _log.LogWarning(
                "POINTS_TRANSFER_SKIPPED_ZERO tx={Tx} points={Points} — yalnız geri alma tətbiq edildi.",
                transactionId, movedPoints);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return;
        }

        await using var insert = new NpgsqlCommand(@"
            INSERT INTO kompasos.points_ledger
                (id, tenant_id, employee_id, delta_points, reason,
                 source_transaction_id, period_start, status, created_at)
            VALUES
                (gen_random_uuid(), @t2, @to, @points, @reason,
                 @tx, @period, 'ACTIVE'::kompasos.points_entry_status, now())", session.Connection, tx);
        // Yeni sətir HƏMİŞƏ çağıranın tenant-ına yazılır — Root scope-da belə `@t` NULL ola
        // bilməz (NOT NULL sütun), ona görə burada `tenantId` birbaşa istifadə olunur.
        insert.Parameters.Add("@t2", NpgsqlDbType.Uuid).Value = tenantId;
        insert.Parameters.Add("@to", NpgsqlDbType.Uuid).Value = toEmployeeId;
        insert.Parameters.Add("@points", NpgsqlDbType.Integer).Value = movedPoints;
        insert.Parameters.Add("@reason", NpgsqlDbType.Text).Value = reason ?? string.Empty;
        insert.Parameters.Add("@tx", NpgsqlDbType.Uuid).Value = transactionId;
        insert.Parameters.Add("@period", NpgsqlDbType.Date).Value = periodStart;

        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        _log.LogInformation(
            "POINTS_TRANSFERRED tx={Tx} from={From} to={To} points={Points} store={Store} gross={Gross}",
            transactionId, fromEmployeeId, toEmployeeId, movedPoints, storeId, grossAmount);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;
}
