using System;
using System.Collections.Generic;
using System.Linq;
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
/// Y-30 (T3) — <see cref="IFineEvidenceSyncReader"/>-in <c>kompasos.fines</c> üzərində
/// implementasiyası: «bu cərimənin foto sübutu HƏQİQƏTƏN uzaq saxlamadadırmı?»
///
/// <para>
/// <b>CANLI SXEM</b> (miqrasiya <c>002_drive_evidence_storage.sql</c>, sxem snapshot-u ilə
/// təsdiqlənib):
/// <code>
/// kompasos.fines(
///     ...
///     photo_evidence_url            text NULL,
///     evidence_drive_file_id        text NULL,
///     evidence_drive_connection_id  uuid NULL  → drive_connections(id),
///     evidence_upload_status        kompasos.sync_status NOT NULL DEFAULT 'SYNCED')
/// </code>
/// <c>kompasos.sync_status</c> = <c>PENDING</c> | <c>SYNCED</c> | <c>CONFLICT</c>.
/// </para>
///
/// <para>
/// <b>NİYƏ TƏKCƏ <c>evidence_upload_status</c> KİFAYƏT ETMİR — bu portun ƏSAS QƏRARI:</b>
/// sütunun DB defoltu <c>'SYNCED'</c>-dir, <see cref="SupabaseFineRepository"/>-nin INSERT
/// sütun siyahısında isə bu sütun YOXDUR. Yəni C# tərəfdə yaradılan HƏR cərimə — şəkli hələ
/// diskdə, yükləmə növbəsində gözləyərkən — bazada dərhal <c>'SYNCED'</c> görünür. Yalnız
/// statusa baxsaydıq bu port HƏMİŞƏ «hər şey yüklənib» deyərdi və Y-30 saxlama qapısı
/// canlı sistemdə TAM HƏRƏKƏTSİZ qalardı (T3 qüsurunun məhz özü).
/// <br/>
/// Ona görə «yükləndi» şərti İKİ sütunun BİRLİKDƏ təsdiqidir: status <c>'SYNCED'</c> VƏ
/// <c>evidence_drive_file_id</c> dolu. Bu ikisini EYNİ vaxtda yazan yeganə yer
/// <c>PostgresUploadOwnerLinkWriter.WriteFineAsync</c>-dir və o, YALNIZ baytlar Drive-a
/// getdikdən sonra işləyir — yəni fayl ID-si faylın orada olduğunun ən güclü sübutudur.
/// </para>
///
/// <para>
/// <b><c>photo_evidence_url</c>-ə TOXUNULMUR:</b> MANUAL_CAMERA axınında o, LOKAL yükləmə
/// növbəsinin spool açarıdır (<see cref="IEvidenceUploadQueue"/>) — «dolu» olması şəklin
/// Drive-da olduğunu SÜBUT ETMİR. Port şərhindəki qarışıqlıq xəbərdarlığı buradadır.
/// </para>
///
/// <para>
/// <b>FAIL-CLOSED (pul kəsintisi qapısıdır):</b> nəticə dəsti «yüklənməmiş» kimi BAŞLAYIR və
/// sətir yalnız yuxarıdakı iki şərtin İKİSİ də təsdiqlənəndə dəstdən çıxarılır. Deməli
/// oxunmayan / tapılmayan / <c>NULL</c> statuslu sətir SAXLANILIR, nəşr edilmir.
/// </para>
///
/// <para>
/// <b>Core müqaviləsindən BİLƏRƏKDƏN FƏRQ:</b> <see cref="IFineEvidenceSyncReader"/> şərhi
/// «tapılmayan id nəticəyə düşmür» deyir (səbəb: başqa tenant-ın sətri). Bu implementasiya
/// əksini edir — tapılmayan id nəticədə QALIR. Səbəb: çağıran
/// (<c>FineReviewUseCase.PublishBatchAsync</c>) buraya YALNIZ artıq yüklənmiş və tenant-i
/// yoxlanmış cərimələrin id-lərini ötürür, yəni «tapılmadı» qanuni cross-tenant hal deyil,
/// ANOMALİYADIR (silinmiş sətir, RLS yarışı). Belə halda sükutla nəşr etmək sübutsuz pul
/// kəsintisi demək olardı.
/// </para>
/// </summary>
public sealed class SupabaseFineEvidenceSyncReader : TenantScopedRepositoryBase, IFineEvidenceSyncReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFineEvidenceSyncReader> _log;

    public SupabaseFineEvidenceSyncReader(IConfigManager config, ILogger<SupabaseFineEvidenceSyncReader> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>
    /// TƏK sorğu — dəst nəşrində yüzlərlə sətir olur, hər cərimə üçün ayrıca gediş-gəliş
    /// «[Bütün Filiallara Göndər]» düyməsini N+1-ə çevirərdi.
    ///
    /// <para>
    /// <b>Niyə <c>::text</c> cast:</b> sütun <c>kompasos.sync_status</c> enum-udur, lakin
    /// köhnə quraşdırmalarda <c>TEXT</c> ola bilər. <c>'SYNCED'::kompasos.sync_status</c>
    /// yazılsaydı TEXT sütunlu bazada sorğu tip uyğunsuzluğu ilə çökərdi; <c>::text</c>
    /// hər iki halda işləyir. İndeks itkisi yoxdur — sətir <c>id = ANY(...)</c> ilə birincil
    /// açardan seçilir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>btrim(...) &lt;&gt; ''</c>:</b> boş sətir <c>NULL</c> deyil, amma fayl ID-si
    /// də deyil — <c>IS NOT NULL</c> tək başına boş sətri «sübut var» sayardı.
    /// </para>
    /// </summary>
    internal const string UnsyncedEvidenceSql = @"
        SELECT f.id,
               (    f.evidence_upload_status::text = 'SYNCED'
                AND f.evidence_drive_file_id IS NOT NULL
                AND btrim(f.evidence_drive_file_id) <> '' ) AS is_synced
          FROM kompasos.fines f
         WHERE f.tenant_id = @t
           AND f.id = ANY(@ids)";

    public async Task<IReadOnlySet<Guid>> UnsyncedEvidenceIdsAsync(
        TenantScope scope, IReadOnlyList<Guid> fineIds, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        if (fineIds is null) throw new ArgumentNullException(nameof(fineIds));

        // Root FAIL-CLOSED: `tenant_id = @t` şərti Root üçün NULL sentinelinə düşərdi və sorğu
        // SIFIR sətir qaytarardı — yəni «heç nə tapılmadı» → hamısı saxlanılar, amma səbəbi
        // görünməz olardı. Root sessiyada şirkət hələ seçilməyibsə açıq mesaj lazımdır.
        if (scope.IsRoot)
            throw new InvalidOperationException(
                "Root (cross-tenant) scope ilə cərimə sübutunun yüklənmə vəziyyəti oxuna bilməz — " +
                "cərimə icmalı BİR şirkətin sənədidir. Root sessiyada əvvəlcə şirkət seçilməlidir.");

        // BOŞ massiv «hamısı» DEYİL: heç nə soruşulmayıbsa cavab da boşdur. Sorğu göndərmək
        // `= ANY('{}')` ilə onsuz da sıfır sətir qaytarardı, sadəcə gediş-gəliş israfı olardı.
        var wanted = fineIds.Distinct().ToArray();
        if (wanted.Length == 0) return EmptySet;

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        var rows = new List<(Guid Id, bool? IsSynced)>(wanted.Length);

        await using var cmd = new NpgsqlCommand(UnsyncedEvidenceSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.TenantId;
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = wanted;

        NpgsqlDataReader r;
        try
        {
            r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException px) when (
            px.SqlState == PostgresErrorCodes.UndefinedColumn ||
            px.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Sükutla «hamısı yüklənib» qaytarmaq sübutsuz kəsintiyə yol açardı; sükutla
            // «hamısı yüklənməyib» isə bütün cərimə icmalını izahsız dondurardı. Açıq xəta.
            throw new InvalidOperationException(
                "kompasos.fines sxemi sübut yüklənməsi sütunlarını daşımır " +
                "(evidence_upload_status / evidence_drive_file_id) — cərimənin foto sübutunun " +
                "Google Drive-a yüklənib-yüklənmədiyi yoxlana bilmədi, ona görə nəşr dayandırıldı. " +
                "Miqrasiyaları (002_drive_evidence_storage.sql) icra edin.", px);
        }

        await using (r)
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                rows.Add((r.GetGuid(0), r.IsDBNull(1) ? null : r.GetBoolean(1)));
        }

        var unsynced = ResolveUnsynced(wanted, rows);

        if (unsynced.Count > 0)
        {
            _log.LogWarning(
                "FINE_EVIDENCE_UNSYNCED tenant={Tenant} asked={Asked} held={Held} — " +
                "sübut şəkli hələ Drive-da təsdiqlənmədiyi üçün bu cərimələr nəşr edilmir",
                scope.TenantId, wanted.Length, unsynced.Count);
        }

        return unsynced;
    }

    /// <summary>
    /// Sorğu nəticəsini FAIL-CLOSED birləşdirir və bu portun bütün təhlükəsizlik dəyəri
    /// məhz burada yaşayır, ona görə DB-siz yoxlana bilən ayrıca funksiyadır.
    ///
    /// <list type="bullet">
    ///   <item>Dəst soruşulan id-lərin HAMISI ilə BAŞLAYIR — yəni sorğu bir sətri
    ///     qaytarmayıbsa (silinib, RLS gizlədib, yarış) həmin cərimə SAXLANILIR.</item>
    ///   <item>Sətir dəstdən yalnız <c>is_synced</c> AÇIQ <c>true</c> olanda çıxarılır;
    ///     <c>null</c> «bilmirəm» deməkdir və bu axında «bilmirəm» = SAXLA.</item>
    /// </list>
    ///
    /// <para>
    /// Əks məntiq (dəsti boş başlatmaq və «yüklənməyib» deyən sətirləri ƏLAVƏ etmək) eyni
    /// nəticəni yalnız HƏR sətir qayıdanda verər, uğursuzluq hallarında isə sükutla «hər şey
    /// qaydasındadır» deyərdi — yəni sübutsuz pul kəsintisi.
    /// </para>
    /// </summary>
    internal static HashSet<Guid> ResolveUnsynced(
        IReadOnlyCollection<Guid> asked, IEnumerable<(Guid Id, bool? IsSynced)> rows)
    {
        var unsynced = new HashSet<Guid>(asked);
        foreach (var (id, isSynced) in rows)
            if (isSynced == true) unsynced.Remove(id);
        return unsynced;
    }

    private static readonly IReadOnlySet<Guid> EmptySet = new HashSet<Guid>();

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                // BOŞ DƏST QAYTARILMIR: boş dəst «hamısının sübutu yerindədir» kimi oxunar və
                // bağlantı nasazlığı sübutsuz pul kəsintisinə çevrilərdi.
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — cərimə sübutunun yüklənmə " +
                    "vəziyyəti oxuna bilmədi, nəşr dayandırıldı.");
        return src;
    }
}
