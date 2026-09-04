using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Yüklənmiş faylın istinadını SAHİB sətrinə yazır — Python `EvidenceUploadWorker.on_uploaded`
/// geri-çağırışının portu.
///
/// <para>
/// <b>Bu, yükləmənin İKİNCİ addımıdır və birincidən az kritik DEYİL:</b> (1) bayt Drive-a gedir,
/// (2) <c>file_id</c> sahib sətrinə yazılır. Addım (2) uğursuz olsa şəkil Drive-da sahibsiz
/// durur, cərimə sətri isə SÜBUTSUZ qalır — halbuki 72 saatlıq etiraz pəncərəsində cərimənin
/// yeganə əsaslandırması odur. Ona görə burada atılan hər istisna
/// <see cref="EvidenceUploadWorker"/> tərəfindən <c>link_pending</c> borcuna çevrilir və
/// təkrarlanır; heç bir hal sükutla udulmur.
/// </para>
///
/// <para>
/// <b>İdempotentdir:</b> təkrar çağırış EYNİ dəyəri yazır, yəni paralel işçinin təkrar cəhdi
/// zərərsizdir.
/// </para>
/// </summary>
public sealed class PostgresUploadOwnerLinkWriter : TenantScopedRepositoryBase, IUploadOwnerLinkWriter
{
    private readonly IConfigManager _config;
    private readonly ILogger<PostgresUploadOwnerLinkWriter> _log;

    public PostgresUploadOwnerLinkWriter(IConfigManager config, ILogger<PostgresUploadOwnerLinkWriter> log)
    {
        _config = config;
        _log = log;
    }

    public async Task WriteAsync(
        TenantScope scope, Guid tenantId, UploadOwnerType ownerType, string ownerId,
        StorageReference reference, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, $"upload_link.{ownerType}");

        if (ownerType == UploadOwnerType.MonthlyFineReport)
        {
            // Aylıq hesabatın «sahib sətri» yoxdur — istinadı `MonthlyFineReportPublisher`
            // özü qaytarır. Burada susmaq DOĞRUDUR və gizli uğursuzluq DEYİL: yazılacaq
            // sütun ümumiyyətlə mövcud deyil.
            return;
        }

        if (!Guid.TryParse(ownerId, out var ownerGuid))
            throw new StorageException(
                $"Sahib ID-si UUID deyil: {ownerId}",
                context: new Dictionary<string, string> { ["owner_type"] = ownerType.ToString() });

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        var rows = ownerType switch
        {
            UploadOwnerType.Fine => await WriteFineAsync(session.Connection, tenantId, ownerGuid, reference, ct).ConfigureAwait(false),
            UploadOwnerType.EmployeeDocument => await WriteSimpleAsync(
                session.Connection,
                "UPDATE kompasos.employee_documents SET file_ref = @ref WHERE id = @id AND tenant_id = @t",
                tenantId, ownerGuid, reference.FileId, ct).ConfigureAwait(false),
            UploadOwnerType.FineAppeal => await WriteSimpleAsync(
                session.Connection,
                "UPDATE kompasos.fine_appeals SET document_ref = @ref WHERE id = @id AND tenant_id = @t",
                tenantId, ownerGuid, reference.FileId, ct).ConfigureAwait(false),
            UploadOwnerType.SupportMessage => await WriteSupportMessageAsync(
                session.Connection, tenantId, ownerGuid, reference, ct).ConfigureAwait(false),
            UploadOwnerType.FieldReport => await WriteFieldReportAsync(
                session.Connection, tenantId, ownerGuid, reference, ct).ConfigureAwait(false),
            _ => throw new StorageException($"Dəstəklənməyən sahib tipi: {ownerType}"),
        };

        if (rows == 0)
        {
            // SIFIR SƏTİR = SÜKUTLU UĞURSUZLUQ RİSKİ. Sahib sətri silinib və ya başqa
            // tenant-a aiddir. `return` etsək element `link_written` sayılar və şəkil əbədi
            // sahibsiz qalardı — ona görə istisna atılır və borc `link_pending`-də qalır.
            throw new StorageException(
                $"Sahib sətri tapılmadı və ya başqa kirayəçiyə aiddir: {ownerType}:{ownerId}",
                context: new Dictionary<string, string>
                {
                    ["owner_type"] = ownerType.ToString(),
                    ["owner_id"] = ownerId,
                });
        }

        _log.LogInformation(
            "EVIDENCE_LINK_WRITTEN owner_type={OwnerType} owner_id={OwnerId} file_id={FileId}",
            ownerType, ownerId, reference.FileId);
    }

    /// <summary>
    /// Cərimə sətri ÜÇ sütunu birlikdə alır: fayl ID-si, HANSI hesabda olduğu və yükləmə
    /// statusu. <c>evidence_drive_connection_id</c> olmadan hesab dəyişikliyindən sonra şəkli
    /// hansı bağlantı ilə açacağımız məlum olmazdı.
    /// </summary>
    private static async Task<int> WriteFineAsync(
        NpgsqlConnection conn, Guid tenantId, Guid fineId, StorageReference reference, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.fines
               SET evidence_drive_file_id = @ref,
                   evidence_drive_connection_id = @conn,
                   evidence_upload_status = 'SYNCED'::kompasos.sync_status
             WHERE id = @id AND tenant_id = @t", conn);
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = reference.FileId;
        cmd.Parameters.Add("@conn", NpgsqlDbType.Uuid).Value = (object?)reference.ConnectionId ?? DBNull.Value;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = fineId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> WriteSimpleAsync(
        NpgsqlConnection conn, string sql, Guid tenantId, Guid ownerId, string fileId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = fileId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ownerId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary><c>support_messages</c>-də <c>tenant_id</c> sütunu YOXDUR — kirayəçi bağlılığı
    /// <c>support_tickets</c> üzərindəndir. Filtri atmaq başqa tenant-ın mesajına yazmağa yol
    /// açardı, ona görə alt-sorğu ilə açıq şəkildə yoxlanılır.</summary>
    private static async Task<int> WriteSupportMessageAsync(
        NpgsqlConnection conn, Guid tenantId, Guid messageId, StorageReference reference, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.support_messages m
               SET attachment_ref = @ref
             WHERE m.id = @id
               AND EXISTS (SELECT 1 FROM kompasos.support_tickets t
                            WHERE t.id = m.ticket_id AND t.tenant_id = @t)", conn);
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = reference.FileId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = messageId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>field_reports.photo_refs</c> MASSIVDİR — bir hesabatda bir neçə foto ola bilər.
    /// <c>array_append</c> DEYİL, şərti əlavə: təkrar cəhd eyni ID-ni İKİNCİ dəfə əlavə
    /// etməməlidir (bağlantı yazısı idempotent olmalıdır).
    /// </summary>
    private static async Task<int> WriteFieldReportAsync(
        NpgsqlConnection conn, Guid tenantId, Guid reportId, StorageReference reference, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.field_reports
               SET photo_refs = array_append(photo_refs, @ref)
             WHERE id = @id AND tenant_id = @t
               AND NOT (@ref = ANY(photo_refs))", conn);
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = reference.FileId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = reportId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (rows > 0) return rows;

        // Sıfır sətir İKİ mənaya gələ bilər: (a) hesabat yoxdur, (b) istinad ARTIQ əlavə edilib
        // (təkrar cəhd). İkincisi UĞURDUR — onu xəta saysaq, borc əbədi təkrarlanardı.
        await using var check = new NpgsqlCommand(
            "SELECT 1 FROM kompasos.field_reports WHERE id = @id AND tenant_id = @t AND @ref = ANY(photo_refs)", conn);
        check.Parameters.Add("@ref", NpgsqlDbType.Text).Value = reference.FileId;
        check.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = reportId;
        check.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        return await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null ? 1 : 0;
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — sübut istinadı yazıla bilmədi.");
        return src;
    }
}
