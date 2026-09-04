using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json;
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
/// <see cref="IEmbeddingStore"/> → <c>kompasos.employees.face_embedding</c>.
/// <para>
/// <b>AYRI CƏDVƏL YOXDUR:</b> canlı sxemada üz vektoru <c>employees</c> sətrinin sütunudur;
/// <c>face_embedding_history</c> isə ARXİVDİR (yenidən-qeydiyyatda köhnə vektor ora köçür),
/// aktiv oxu mənbəyi deyil. <see cref="InMemoryEmbeddingStore"/> başlığındakı
/// «<c>face_embedding_history</c>-dan oxuyacaq» qeydi SƏHVDİR — burada düzəldilir.
/// </para>
/// <para>
/// <b>ŞİFRƏLƏNMİŞ SƏTİRLƏR BURAXILIR (MƏLUM BOŞLUQ):</b> Python
/// <c>PostgresFaceEmbeddingRepository</c> vektoru JSON massivi kimi seriallaşdırıb
/// <c>EncryptionService</c> (AES-256-GCM, AAD = <c>face_embedding:{employee_id}</c>) ilə
/// şifrələyərək yazır. C# tərəfdə həmin açar sxemi və AAD ilə uyğun deşifrator HƏLƏ YOXDUR
/// (<c>SecretCipher</c> AAD dəstəkləmir). Ona görə bu adapter YALNIZ açıq JSON massivini
/// oxuyur; deşifrə tələb edən sətir SÜKUTLA ATILMIR — <c>FACE_EMBEDDING_UNREADABLE</c>
/// xəbərdarlığı ilə buraxılır. Bax hesabat.
/// </para>
/// <para>
/// <b>Tenant:</b> port imzasında tenant yoxdur — <see cref="KompasConfig.TenantId"/>
/// istifadə olunur. Konfiqurasiyada yoxdursa Root scope-a düşür (cross-tenant oxu) və
/// bu, xəbərdarlıqla log-a yazılır: biometrik cədvəldə sükutlu cross-tenant oxu qəbuledilməzdir.
/// </para>
/// </summary>
public sealed class SupabaseEmbeddingStore : TenantScopedRepositoryBase, IEmbeddingStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmbeddingStore> _log;

    public SupabaseEmbeddingStore(IConfigManager config, ILogger<SupabaseEmbeddingStore> log)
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

    public async IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) yield break;   // oxu yolu — DSN yoxdursa boş axın normaldır.

        var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
        var tenantId = cfg?.TenantId;
        if (tenantId is null)
            _log.LogWarning("FACE_EMBEDDING_NO_TENANT — kompasos.config-də TenantId yoxdur, " +
                            "oxu bütün tenant-ları əhatə edir.");

        var scope = tenantId is Guid t ? TenantScope.Create(t) : TenantScope.Root;
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, face_embedding
              FROM kompasos.employees
             WHERE is_active = TRUE
               AND face_embedding IS NOT NULL
               AND (@t::uuid IS NULL OR tenant_id = @t)
             ORDER BY id", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;

        // Streaming reader — bütün vektorları RAM-a yığmırıq: `IAsyncEnumerable` seçiminin
        // bütün mənası minlərlə işçidə yaddaş partlamasının qarşısını almaqdır.
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var employeeId = r.GetGuid(0);
            var raw = r.GetString(1);
            var vector = TryParseVector(raw);
            if (vector is null)
            {
                _log.LogWarning(
                    "FACE_EMBEDDING_UNREADABLE emp={Emp} — dəyər açıq JSON massivi deyil " +
                    "(çox güman Python EncryptionService token-i). Sətir buraxıldı.",
                    employeeId);
                continue;
            }
            yield return new EmbeddingRow(employeeId, vector);
        }
    }

    /// <summary>
    /// Python tərəfin seçdiyi format: JSON massivi (<c>pickle</c> RƏDD edilib — deşifrə edən
    /// tərəf ixtiyari kod icra edə bilərdi; xam bayt isə vektor ölçüsünü koda hardcode edərdi).
    /// Format uyğun gəlmirsə <c>null</c> — çağıran xəbərdarlıq yazır.
    /// </summary>
    private static float[]? TryParseVector(string raw)
    {
        var trimmed = raw.AsSpan().Trim();
        if (trimmed.Length == 0 || trimmed[0] != '[') return null;
        try
        {
            return JsonSerializer.Deserialize<float[]>(raw);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
