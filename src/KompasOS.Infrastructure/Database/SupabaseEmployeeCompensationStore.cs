using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// İşçi maaşının REAL Postgres anbarı — <c>kompasos.employee_compensation</c>.
///
/// <para>
/// <b>Nə sınmışdı:</b> «Toplu Əməliyyatlar» ekranında «İcra et» «Əməliyyat alınmadı,
/// loga baxın» verirdi. Portun YEGANƏ implementasiyası
/// <see cref="UnavailableEmployeeCompensationStore"/> — fail-loud stub — idi, çünki
/// canlı sxemdə maaşla bağlı nə cədvəl, nə sütun vardı. Toplu maaş dəyişikliyi buna görə
/// heç vaxt icra oluna bilmirdi (köçürmə və rol dəyişikliyi isə işləyirdi).
/// Cədvəl <c>015-employee-compensation.sql</c> ilə gəlir.
/// </para>
///
/// <para>
/// <b>Tenant haradan gəlir:</b> port imzasında tenant YOXDUR
/// (<c>UpdateMonthlyAsync(employeeId, salary)</c>), ona görə kirayəçi config-dən oxunur —
/// eyni naxış <see cref="SupabaseDeviceStore"/>-dadır. Tenant yoxdursa sətir yazılmır və
/// səbəb AÇIQ deyilir: sahibsiz maaş sətri hansı şirkətə aid olduğu bilinməyən puldur.
/// </para>
///
/// <para>
/// <b><c>changed_at</c> yazılmır:</b> onu DB trigger-i (<c>enforce_compensation_changed_at</c>)
/// server vaxtı ilə doldurur — TIME-1 qaydası (CLAUDE.md §4): vaxt möhürü klientdən
/// qəbul edilmir. Kod tərəfi onu göndərməməklə eyni qaydanı tətbiq edir.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeCompensationStore : IEmployeeCompensationStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeCompensationStore> _log;

    public SupabaseEmployeeCompensationStore(
        IConfigManager config, ILogger<SupabaseEmployeeCompensationStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Mərkəzi bağlantı hovuzu (Y-15) — per-repozitoriya hovuz Supabase pooler-in sessiya
    /// limitini tükədirdi. Eyni naxış <see cref="SupabaseDeviceStore"/>-dadır.
    /// </summary>
    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
        => await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);

    private async Task<Guid?> GetConfiguredTenantAsync(CancellationToken ct)
    {
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
        return cfg?.TenantId;
    }

    /// <summary>
    /// UPSERT — işçinin maaşı bir sətirdir, tarixçə <c>audit_logs</c>-dadır (bax miqrasiya
    /// şərhi). <c>ON CONFLICT</c> açarı cədvəlin PK-si ilə eynidir, yəni ikinci dəyişiklik
    /// birincini əvəz edir, dublikat yaratmır.
    /// </summary>
    public const string UpsertSql = @"
        INSERT INTO kompasos.employee_compensation
            (tenant_id, employee_id, monthly_amount, currency, changed_by)
        VALUES (@tenantId, @employeeId, @amount, @currency, @changedBy)
        ON CONFLICT (tenant_id, employee_id) DO UPDATE SET
            monthly_amount = EXCLUDED.monthly_amount,
            currency       = EXCLUDED.currency,
            changed_by     = EXCLUDED.changed_by";

    public async Task UpdateMonthlyAsync(
        Guid employeeId, Money newSalary, CancellationToken cancellationToken = default)
    {
        if (employeeId == Guid.Empty)
            throw new ArgumentException("İşçi kimliyi boş ola bilməz.", nameof(employeeId));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — maaş dəyişikliyi yazıla bilmədi.");

        var tenantId = await GetConfiguredTenantAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "kompasos.config-də TenantId yoxdur — maaş hansı şirkətə yazılacağı məlum deyil.");

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@amount", NpgsqlDbType.Numeric).Value = newSalary.Amount;
        cmd.Parameters.Add("@currency", NpgsqlDbType.Text).Value = Money.Currency;
        // `changed_by` audit üçün ƏLAVƏdir, əsas iz `audit_logs`-dadır. Port imzasında
        // aktor yoxdur, ona görə sütun NULL qalır — uydurulmuş id yazmaq audit izini
        // YALANLAŞDIRARDI (eyni qərar `SupabaseDeviceStore.ApproveAsync`-də də verilib).
        cmd.Parameters.Add("@changedBy", NpgsqlDbType.Uuid).Value = DBNull.Value;

        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            // Cədvəl yoxdur — `015-employee-compensation.sql` hələ tətbiq olunmayıb.
            //
            // Xam Postgres xətasını yuxarı buraxmaq İZAHI İTİRƏRDİ: istifadəçi
            // «42P01 relation does not exist» görərdi. Əvvəlki fail-loud stub-ın MƏTNİ
            // konkret və hərəkətə çağıran idi — onu qoruyuruq, çünki operator üçün
            // yeganə lazımlı məlumat «miqrasiya tətbiq olunmalıdır»dır.
            _log.LogError(ex, "COMPENSATION_TABLE_MISSING — 015 miqrasiyası tətbiq olunmayıb.");
            throw new NotSupportedException(UnavailableEmployeeCompensationStore.Reason, ex);
        }

        _log.LogInformation(
            "COMPENSATION_UPDATED employee={EmployeeId} amount={Amount} {Currency}",
            employeeId, newSalary.Amount, Money.Currency);
    }
}
