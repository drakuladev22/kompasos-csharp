using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Y-30 (D2) — <see cref="IFineReviewEmployeeStatusReader"/>-in <c>kompasos.employees</c>
/// üzərində implementasiyası: «bu işçi nəşr ANINDA hələ aktivdirmi?»
///
/// <para>
/// <b>Niyə ayrıca port (mövcud <see cref="IEmployeeDirectory"/> yerinə):</b> kataloq siyahı
/// qaytarır və UI üçün ad/rol/vəzifə birləşdirir; burada isə TƏK sətrin TƏK boolean sualı var
/// və cavab PUL qərarına təsir edir. Siyahı portunun <c>LIMIT</c>-i və ya sıralaması sükutla
/// dəyişsə cərimə nəşri yanlış qərar verərdi.
/// </para>
///
/// <para>
/// <b>İKİ şərt, biri deyil:</b> <c>is_active = TRUE</c> VƏ <c>data_anonymized_at IS NULL</c>.
/// Anonimləşdirilmiş işçinin sətri texniki olaraq qala bilər, amma şəxsi məlumatı silinib —
/// belə hesab nə giriş edə bilər, nə də etiraz yaza bilər, yəni cərimənin etiraz pəncərəsi
/// ONUN üçün heç vaxt açılmaz. Eyni cüt süzgəc <see cref="SupabaseEmployeeDirectory"/>-nin
/// filial işçiləri sorğusunda da işlədilir.
/// </para>
///
/// <para>
/// <b>FAIL-CLOSED:</b> <c>EXISTS</c> forması «tapılmadı» ilə «deaktivdir» arasında fərq
/// qoymur və hər ikisinə <c>false</c> deyir — port müqaviləsinin tələb etdiyi davranış
/// (<c>FineReviewUseCase.IsEmployeeInactiveAsync</c> bunu «nəşr etmə» kimi oxuyur). Silinmiş
/// və ya başqa kirayəçiyə köçürülmüş işçiyə cərimə nəşr etmək struktur olaraq yanlışdır.
/// </para>
/// </summary>
public sealed class SupabaseFineReviewEmployeeStatusReader
    : TenantScopedRepositoryBase, IFineReviewEmployeeStatusReader
{
    private readonly IConfigManager _config;

    public SupabaseFineReviewEmployeeStatusReader(IConfigManager config) => _config = config;

    /// <summary>
    /// <c>tenant_id</c> şərti RLS-ə ƏLAVƏDİR, onun əvəzi deyil: RLS siyasəti bir miqrasiyada
    /// söndürülsə belə bu sorğu başqa şirkətin işçisini «aktiv» kimi oxuya bilməz.
    /// </summary>
    internal const string IsActiveSql = @"
        SELECT EXISTS (
            SELECT 1
              FROM kompasos.employees e
             WHERE e.id = @id
               AND e.tenant_id = @t
               AND e.is_active = TRUE
               AND e.data_anonymized_at IS NULL)";

    public async Task<bool> IsActiveAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        // Root FAIL-CLOSED — `SupabaseFineEvidenceSyncReader` ilə eyni əsaslandırma: Root
        // sentineli ilə tenant şərti heç bir sətrə uyğun gəlməzdi və nəticə səssizcə
        // «işçi deaktivdir» olardı. Səbəbi görünən istisna lazımdır.
        if (scope.IsRoot)
            throw new InvalidOperationException(
                "Root (cross-tenant) scope ilə işçinin aktivliyi oxuna bilməz — cərimə icmalı " +
                "BİR şirkətin sənədidir. Root sessiyada əvvəlcə şirkət seçilməlidir.");

        // Boş ID «hər işçi» demək DEYİL. Sükutla `false` qaytarsaydıq korlanmış sətir
        // «deaktiv işçi» kimi görünər və səbəb HR ekranında yanlış izah olunardı.
        if (employeeId == Guid.Empty)
            throw new ArgumentException("İşçi ID-si boş ola bilməz.", nameof(employeeId));

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(IsActiveSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;

        try
        {
            return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }
        catch (PostgresException px) when (
            px.SqlState == PostgresErrorCodes.UndefinedColumn ||
            px.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            throw new InvalidOperationException(
                "kompasos.employees sxemi gözlənilən sütunları daşımır " +
                "(tenant_id / is_active / data_anonymized_at) — işçinin aktivliyi yoxlana " +
                "bilmədi, ona görə cərimə nəşri dayandırıldı. Miqrasiyaları icra edin.", px);
        }
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                // `true` qaytarmaq bağlantı nasazlığını «işçi aktivdir» kimi oxuyub nəşrə yol
                // açardı; `false` isə bütün icmalı izahsız saxlayardı. Açıq istisna.
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — işçinin aktivliyi oxuna " +
                    "bilmədi, cərimə nəşri dayandırıldı.");
        return src;
    }
}
