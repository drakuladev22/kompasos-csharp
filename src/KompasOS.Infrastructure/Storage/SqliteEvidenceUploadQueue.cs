using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>Növbənin tənzimlənən dəyərləri.</summary>
public sealed record EvidenceQueueOptions
{
    /// <summary>Təkrar cəhd cədvəli — <see cref="Persistence.OfflineBufferDrainService"/> ilə
    /// EYNİ (30s → 2dq → 10dq). İki fərqli gözləmə davranışı olsaydı, nasazlıq zamanı sistemin
    /// nə vaxt təkrar cəhd edəcəyini proqnozlaşdırmaq çətinləşərdi.</summary>
    public IReadOnlyList<int> BackoffSeconds { get; init; } = new[] { 30, 120, 600 };

    /// <summary>
    /// Claim edilmiş elementin «köhnəlmə» müddəti. Backoff cədvəlinin ƏN UZUN addımı ilə
    /// uzlaşdırılıb: daha qısası hələ yüklənməkdə olan böyük faylı ikinci işçiyə verərdi, daha
    /// uzunu isə çökmüş prosesin elementini lazımsız yerə gözlədərdi.
    /// </summary>
    public int ClaimStaleAfterSeconds { get; init; } = 600;

    public int MaxUploadBytes { get; init; } = EvidencePayloadValidator.DefaultMaxUploadBytes;
}

/// <summary>
/// Python `storage/upload_queue.py::EvidenceUploadQueue` portu — yüklənməni gözləyən faylların
/// SQLite indeksi + disk spool-u.
///
/// <para>
/// <b>Niyə ayrıca növbə, <see cref="IOfflineBuffer"/> deyil:</b> offline bufer DB SƏTİRLƏRİNİN
/// outbox-udur (JSON payload). Şəkil megabaytlarla ikili məlumatdır — onu Base64-lə SQLite
/// sütununa yazmaq faylı ~33% şişirdər və hər oxunuşda bütün sətri yaddaşa gətirərdi. Ona görə
/// EYNİ NAXIŞ, lakin baytlar diskdə ayrıca spool faylındadır.
/// </para>
///
/// <para>
/// <b>NÖVBƏ ELEMENTİ «CLAIM» EDİLİR (yarış vəziyyəti).</b> Sadə oxuma ilə iki işçi (kiosk prosesi
/// + admin paneli, və ya proqramın iki nüsxəsi) EYNİ sətri görür və eyni şəkli Drive-a İKİ dəfə
/// yükləyirdi: yetim fayl, boşuna kvota və <c>fines</c> sətrində hansı <c>file_id</c>-nin
/// qaldığı təsadüfə bağlı. İndi seçim atomikdir — <c>BEGIN IMMEDIATE</c> daxilində sətir
/// <c>PROCESSING</c>-ə keçir və ikinci işçi onu ÜMUMİYYƏTLƏ görmür. Proses <c>PROCESSING</c>-də
/// çöksə element ƏBƏDİ ilişmir: <c>next_attempt_at</c> köhnəlmə anına təyin olunur.
/// </para>
///
/// <para>
/// <b>Tək-yazıcı intizamı:</b> bütün yazılar <see cref="SemaphoreSlim"/>-dən keçir. <c>lock</c>
/// DEYİL — kilid daxilində <c>await</c> var. Python versiyasının <c>threading.RLock</c>-u burada
/// eyni rolu oynayır, lakin async konteksti bloklamır.
/// </para>
/// </summary>
// Spool şifrələməsi `SecretCipher` → DPAPI-yə söykənir; WPF host onsuz da win-x64.
// Annotasiya `SupabaseTelegramConfigRepository`-dəki eyni qərardır — çağırış yerləri
// `IEvidenceUploadQueue` interfeysindən keçdiyi üçün xəbərdarlıq yayılmır.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SqliteEvidenceUploadQueue : IEvidenceUploadQueue, IDisposable
{
    private readonly string _connectionString;
    private readonly string _spoolDirectory;
    private readonly Guid _tenantId;
    private readonly EvidenceQueueOptions _options;

    /// <summary>
    /// #54 — <c>MAX_UPLOAD_SIZE_BYTES</c>-in CANLI mənbəyi. <c>null</c> olduqda
    /// <see cref="EvidenceQueueOptions.MaxUploadBytes"/> qalır (test/erkən-boot yolu).
    /// </summary>
    private readonly Func<CancellationToken, ValueTask<int>>? _maxUploadBytesResolver;
    private int? _resolvedMaxUploadBytes;

    /// <summary>
    /// Həddi bir dəfə oxuyub keşləyir — hər sübut şəkli üçün DB round-trip-i növbəyə
    /// yazma yolunu yavaşladardı. Dəyər dəyişəndə növbə obyekti onsuz da yenidən qurulur
    /// (<see cref="DriveScopeFactory"/> tenant qrafını atır).
    /// </summary>
    private async ValueTask<int> ResolveMaxUploadBytesAsync(CancellationToken ct)
    {
        if (_resolvedMaxUploadBytes is int cached) return cached;
        if (_maxUploadBytesResolver is null)
            return (int)(_resolvedMaxUploadBytes = _options.MaxUploadBytes);

        var bytes = await _maxUploadBytesResolver(ct).ConfigureAwait(false);
        return (int)(_resolvedMaxUploadBytes = bytes);
    }
    private readonly SecretCipher? _cipher;
    private readonly ILogger<SqliteEvidenceUploadQueue> _log;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private const string SelectAll = @"
        SELECT id, tenant_id, owner_type, owner_id, store_id, filename, spool_path, taken_at,
               attempts, status, last_error, is_encrypted, drive_file_id, connection_id, link_pending
          FROM evidence_uploads";

    /// <summary>
    /// </summary>
    /// <param name="tenantId">
    /// MƏCBURİDİR. Növbə faylı DATA QOVLUĞUNA bağlıdır, tenant-a YOX — maşın tenant
    /// DƏYİŞDİRİLƏRƏK yenidən quraşdırılsa, köhnə tenant-ın gözləyən sətirləri qalır. Filtrsiz
    /// claim onları CARİ tenant-ın Drive-ına yükləyərdi: <c>file_id</c> A-nın <c>fines</c>
    /// sətrinə yazılır, fayl isə B-nin Drive-ındadır — sübut zənciri sükutla qırılır.
    /// </param>
    /// <param name="cipher">
    /// <c>null</c> verilərsə spool faylları AÇIQ yazılır — bu, sənədləşdirilmiş sınaq/dev
    /// vəziyyətidir, sükutla «təhlükəsizdir» görünən YALANÇI qat DEYİL. İstehsalatda kompozisiya
    /// kökü onu HƏMİŞƏ ötürür.
    /// </param>
    public SqliteEvidenceUploadQueue(
        Guid tenantId,
        ILogger<SqliteEvidenceUploadQueue> log,
        SecretCipher? cipher = null,
        string? dbPath = null,
        string? spoolDirectory = null,
        EvidenceQueueOptions? options = null,
        Func<CancellationToken, ValueTask<int>>? maxUploadBytesResolver = null)
    {
        _maxUploadBytesResolver = maxUploadBytesResolver;
        if (tenantId == Guid.Empty)
            throw new ArgumentException(
                "`tenantId` boş ola bilməz — növbə kirayəçiyə bağlıdır.", nameof(tenantId));

        _tenantId = tenantId;
        _log = log;
        _cipher = cipher;
        _options = options ?? new EvidenceQueueOptions();


        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var path = dbPath ?? Path.Combine(programData, "KompasOS", "evidence_uploads.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        _spoolDirectory = spoolDirectory ?? Path.Combine(Path.GetDirectoryName(path)!, "evidence_spool");
        Directory.CreateDirectory(_spoolDirectory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        InitializeSchema();
    }

    public void Dispose() => _writeGate.Dispose();

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode=WAL;
            -- `synchronous=FULL` (offline bufer-dəki NORMAL-dan FƏRQLİ): sətir spool FAYLINA
            -- istinad edir. Elektrik kəsilməsində DB sətri itsə, fayl diskdə sahibsiz qalar və
            -- onu tapan mexanizm YOXDUR — yəni sübut sükutla itər.
            PRAGMA synchronous=FULL;

            CREATE TABLE IF NOT EXISTS evidence_uploads (
                id              TEXT PRIMARY KEY,
                seq             INTEGER NOT NULL,
                tenant_id       TEXT NOT NULL,
                owner_type      TEXT NOT NULL,
                owner_id        TEXT NOT NULL,
                store_id        TEXT NOT NULL,
                filename        TEXT NOT NULL,
                spool_path      TEXT NOT NULL,
                taken_at        TEXT NOT NULL,
                status          TEXT NOT NULL DEFAULT 'PENDING'
                                    CHECK (status IN ('PENDING', 'PROCESSING', 'UPLOADED',
                                                      'FAILED', 'REJECTED')),
                attempts        INTEGER NOT NULL DEFAULT 0,
                last_error      TEXT,
                queued_at       TEXT NOT NULL,
                next_attempt_at TEXT NOT NULL,
                uploaded_at     TEXT,
                drive_file_id   TEXT,
                connection_id   TEXT,
                is_encrypted    INTEGER NOT NULL DEFAULT 0,
                link_pending    INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS idx_evidence_ready
                ON evidence_uploads (status, next_attempt_at, seq);

            -- Ayrıca `seq` indeksi: `MAX(seq)` hər əlavədə hesablanır və kompozit indeks bunun
            -- üçün İŞLƏMİR (onun BİRİNCİ sütunu `status`-dur) — yəni növbə böyüdükcə HƏR şəkil
            -- əlavəsi yavaşlayardı. Bu indekslə SQLite indeksin son yarpağını oxuyur.
            CREATE INDEX IF NOT EXISTS idx_evidence_seq ON evidence_uploads (seq);

            CREATE INDEX IF NOT EXISTS idx_evidence_links
                ON evidence_uploads (status, link_pending, next_attempt_at, seq);
        ";
        cmd.ExecuteNonQuery();
        _log.LogInformation("EVIDENCE_QUEUE_READY tenant={Tenant} spool={Spool}", _tenantId, _spoolDirectory);
    }

    // -------------------------------- yazma ---------------------------------- //

    public async Task<string> EnqueueAsync(
        Guid tenantId, UploadOwnerType ownerType, string ownerId, Guid storeId,
        string fileName, byte[] content, DateTimeOffset takenAtUtc, DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        // KİRAYƏÇİ UYĞUNLUĞU: sətir bu növbənin sahibindən BAŞQA kirayəçiyə yazıla bilməz.
        // Yazılsaydı, sətir DƏRHAL «görünməz» olardı — tenant filtri onu heç bir seçimə
        // buraxmazdı — və şəkil sükutla əbədi növbədə qalardı. Açıq xəta bu sükutu əvəz edir.
        if (tenantId != _tenantId)
            throw new ArgumentException(
                $"Növbə başqa kirayəçinin sətrini qəbul etmir (növbə: {_tenantId}, sətir: {tenantId})",
                nameof(tenantId));

        // ÖN-ŞƏRT DİSKƏ YAZMAZDAN ƏVVƏL: yararsız fayl növbəyə DÜŞMÜR. Burada yoxlanmasaydı,
        // fayl diskə düşər, PENDING qalar və hər 10 dəqiqədən bir eyni cavabla rədd edilərdi.
        // İstisna QƏSDƏN yuxarı ötürülür: operator səbəbi dərhal ekranda görməlidir.
        try
        {
            EvidencePayloadValidator.Validate(
                content, fileName,
                await ResolveMaxUploadBytesAsync(ct).ConfigureAwait(false), ownerType);
        }
        catch (EvidenceValidationException ex)
        {
            _log.LogWarning(
                "EVIDENCE_UPLOAD_REJECTED_AT_ENQUEUE owner_type={OwnerType} owner_id={OwnerId} bytes={Bytes} reason={Reason}",
                ownerType, ownerId, content?.Length ?? 0, ex.Message);
            throw;
        }

        var entryId = Guid.NewGuid().ToString();
        var spoolPath = Path.Combine(_spoolDirectory, entryId + ".bin");

        // ŞİFRƏLƏMƏ VALIDASİYADAN SONRA, DİSKƏ YAZMAZDAN ƏVVƏL.
        // Şifrələmə uğursuz olsa (açar yüklənməyib) SÜKUTLA AÇIQ YAZILMIR — istisna yuxarı
        // ötürülür: heç nə hələ diskə/DB-yə yazılmayıb, operator «yenidən cəhd edin» görür və
        // şəkli İTİRMİR (foto hələ ekranındadır).
        var isEncrypted = _cipher is not null;
        var toWrite = isEncrypted ? _cipher!.EncryptBytes(content!, SpoolContext(entryId)) : content!;

        // Əvvəlcə DİSKƏ, sonra indeksə: tərsi olsaydı, aradakı çökmə «növbədə var, faylı yoxdur»
        // vəziyyəti yaradardı.
        try
        {
            await File.WriteAllBytesAsync(spoolPath, toWrite, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Disk dolu/icazə itib — YARIMÇIQ fayl qala bilər. Heç bir DB sətri ona istinad
            // ETMİR (aşağıdakı INSERT buraya heç vaxt çatmır), ona görə fayl silinməsə ƏBƏDİ
            // YETİM qalardı və heç bir sweep mexanizmi onu tapmazdı. Məhz disk-dolu insidenti
            // zamanı bu TƏKRARLANIR (hər cəhd yeni `entryId` alır) — yəni təmizləmə olmasa
            // insident tədricən AĞIRLAŞARDI.
            TryDeleteSpool(spoolPath);
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteSpool(spoolPath);
            throw;
        }

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            long seq;
            await using (var seqCmd = conn.CreateCommand())
            {
                seqCmd.Transaction = tx;
                seqCmd.CommandText = "SELECT COALESCE(MAX(seq), 0) + 1 FROM evidence_uploads";
                seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            await using (var insert = conn.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = @"
                    INSERT INTO evidence_uploads
                        (id, seq, tenant_id, owner_type, owner_id, store_id, filename, spool_path,
                         taken_at, status, attempts, queued_at, next_attempt_at, is_encrypted, link_pending)
                    VALUES ($id, $seq, $t, $ot, $oid, $s, $fn, $sp, $ta, 'PENDING', 0, $q, $n, $enc, 0)";
                insert.Parameters.AddWithValue("$id", entryId);
                insert.Parameters.AddWithValue("$seq", seq);
                insert.Parameters.AddWithValue("$t", tenantId.ToString());
                insert.Parameters.AddWithValue("$ot", ownerType.ToString());
                insert.Parameters.AddWithValue("$oid", ownerId);
                insert.Parameters.AddWithValue("$s", storeId.ToString());
                insert.Parameters.AddWithValue("$fn", fileName);
                insert.Parameters.AddWithValue("$sp", spoolPath);
                insert.Parameters.AddWithValue("$ta", Iso(takenAtUtc));
                insert.Parameters.AddWithValue("$q", Iso(nowUtc));
                insert.Parameters.AddWithValue("$n", Iso(nowUtc));
                insert.Parameters.AddWithValue("$enc", isEncrypted ? 1 : 0);
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // İndeks yazısı alınmadısa spool faylı yetim qalmamalıdır.
            TryDeleteSpool(spoolPath);
            throw;
        }
        finally
        {
            _writeGate.Release();
        }

        _log.LogInformation(
            "EVIDENCE_UPLOAD_QUEUED owner_type={OwnerType} owner_id={OwnerId} bytes={Bytes} encrypted={Encrypted}",
            ownerType, ownerId, content!.Length, isEncrypted);
        return entryId;
    }

    // -------------------------------- oxuma ---------------------------------- //

    public async Task<IReadOnlyList<PendingUpload>> ListPendingAsync(
        DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = SelectAll + @"
             WHERE status = 'PENDING' AND next_attempt_at <= $now AND tenant_id = $t
             ORDER BY seq LIMIT $lim";
        cmd.Parameters.AddWithValue("$now", Iso(nowUtc));
        cmd.Parameters.AddWithValue("$t", _tenantId.ToString());
        cmd.Parameters.AddWithValue("$lim", limit);
        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PendingUpload>> ClaimPendingAsync(
        DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
    {
        var staleAt = nowUtc.AddSeconds(StaleAfterSeconds());
        var claimed = new List<PendingUpload>();

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            // `deferred: false` → `BEGIN IMMEDIATE`: yazı kilidi DƏRHAL alınır, yəni ikinci
            // proses (fərqli bağlantı, hətta fərqli tətbiq nüsxəsi) tranzaksiya bitənə qədər
            // gözləyir və sonra artıq `PROCESSING` olan sətri GÖRMÜR.
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, ct).ConfigureAwait(false);

            await using (var select = conn.CreateCommand())
            {
                select.Transaction = tx;
                select.CommandText = SelectAll + @"
                     WHERE next_attempt_at <= $now
                       AND status IN ('PENDING', 'PROCESSING')
                       AND tenant_id = $t
                     ORDER BY seq LIMIT $lim";
                select.Parameters.AddWithValue("$now", Iso(nowUtc));
                select.Parameters.AddWithValue("$t", _tenantId.ToString());
                select.Parameters.AddWithValue("$lim", limit);
                claimed.AddRange(await ReadAllAsync(select, ct).ConfigureAwait(false));
            }

            foreach (var item in claimed)
            {
                await using var update = conn.CreateCommand();
                update.Transaction = tx;
                update.CommandText =
                    "UPDATE evidence_uploads SET status = 'PROCESSING', next_attempt_at = $stale WHERE id = $id";
                update.Parameters.AddWithValue("$stale", Iso(staleAt));
                update.Parameters.AddWithValue("$id", item.Id);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }

        // Statusu AÇIQ şəkildə düzəldirik: sətirlər UPDATE-dən ƏVVƏL oxunub, yəni onlarda hələ
        // `PENDING` yazılıdır. Çağırana «hələ gözləyir» deyən obyekt vermək, elementin artıq
        // tutulduğu faktını gizlədərdi.
        return claimed.ConvertAll(i => i with { Status = UploadStatus.Processing });
    }

    public async Task ReleaseAsync(
        IReadOnlyList<string> entryIds, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        if (entryIds is null || entryIds.Count == 0) return;

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            foreach (var entryId in entryIds)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    UPDATE evidence_uploads SET status = 'PENDING', next_attempt_at = $now
                     WHERE id = $id AND status = 'PROCESSING'";
                cmd.Parameters.AddWithValue("$now", Iso(nowUtc));
                cmd.Parameters.AddWithValue("$id", entryId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public async Task<PendingUpload?> GetAsync(string entryId, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = SelectAll + " WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", entryId);
        var rows = await ReadAllAsync(cmd, ct).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    public async Task<byte[]> ReadPlaintextAsync(PendingUpload item, CancellationToken ct = default)
    {
        var raw = await File.ReadAllBytesAsync(item.SpoolPath, ct).ConfigureAwait(false);
        if (!item.IsEncrypted) return raw;

        // `_cipher is null` burada OLA BİLMƏZ: `is_encrypted = 1` sətri YALNIZ şifrələmə verilmiş
        // konstruktorda yarana bilər. Yenə də `null` olarsa (eyni SQLite faylı ardınca
        // şifrələməsiz konstruktorla açılıbsa — qeyri-adi, amma mümkün əməliyyat xətası), aydın
        // mesajla dayanmaq sükutla şifrəli zibili Drive-a göndərməkdən qat-qat üstündür.
        if (_cipher is null)
            throw new StorageException(
                "Sətir şifrəli işarələnib, lakin bu növbə şifrələmə xidməti OLMADAN qurulub — konfiqurasiya uyğunsuzluğu",
                context: new Dictionary<string, string> { ["entry_id"] = item.Id });

        return _cipher.DecryptBytes(raw, SpoolContext(item.Id));
    }

    public async Task<IReadOnlyDictionary<UploadStatus, int>> GetCountsAsync(CancellationToken ct = default)
    {
        var counts = new Dictionary<UploadStatus, int>();
        foreach (UploadStatus status in Enum.GetValues<UploadStatus>()) counts[status] = 0;

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT status, COUNT(*) FROM evidence_uploads WHERE tenant_id = $t GROUP BY status";
        cmd.Parameters.AddWithValue("$t", _tenantId.ToString());
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            counts[ParseStatus(r.GetString(0))] = (int)r.GetInt64(1);
        return counts;
    }

    // ------------------------------ vəziyyət --------------------------------- //

    public async Task MarkUploadedAsync(
        string entryId, StorageReference reference, DateTimeOffset nowUtc,
        bool deleteSpool = true, CancellationToken ct = default)
    {
        string? spoolPath = null;

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (var read = conn.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT spool_path FROM evidence_uploads WHERE id = $id";
                read.Parameters.AddWithValue("$id", entryId);
                spoolPath = await read.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            }

            await using (var update = conn.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = @"
                    UPDATE evidence_uploads
                       SET status = 'UPLOADED', uploaded_at = $at, drive_file_id = $fid,
                           connection_id = $cid, last_error = NULL
                     WHERE id = $id";
                update.Parameters.AddWithValue("$at", Iso(nowUtc));
                update.Parameters.AddWithValue("$fid", reference.FileId);
                update.Parameters.AddWithValue("$cid", (object?)reference.ConnectionId?.ToString() ?? DBNull.Value);
                update.Parameters.AddWithValue("$id", entryId);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }

        // Şəkil artıq Drive-dadır — lokal surət yalnız disk yeyir.
        if (deleteSpool && spoolPath is not null) TryDeleteSpool(spoolPath);
    }

    public async Task<DateTimeOffset> MarkFailedAsync(
        string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var (attempts, nextAt) = await BumpAttemptAsync(
            entryId, nowUtc,
            // `status = 'PENDING'` MƏCBURİDİR: element artıq `ClaimPendingAsync` ilə
            // `PROCESSING`-ə keçirilib və onu geri qaytarmasaq, backoff bitəndən sonra da
            // `PENDING` seçiminə düşməzdi.
            @"UPDATE evidence_uploads
                 SET status = 'PENDING', attempts = $a, last_error = $e, next_attempt_at = $n
               WHERE id = $id",
            error, ct).ConfigureAwait(false);

        _log.LogWarning(
            "EVIDENCE_UPLOAD_RETRY entry_id={EntryId} attempts={Attempts} next_attempt_at={Next}",
            entryId, attempts, nextAt);
        return nextAt;
    }

    public async Task MarkRejectedAsync(
        string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                UPDATE evidence_uploads SET status = 'REJECTED', last_error = $e, next_attempt_at = $n
                 WHERE id = $id";
            cmd.Parameters.AddWithValue("$e", Truncate(error));
            cmd.Parameters.AddWithValue("$n", Iso(nowUtc));
            cmd.Parameters.AddWithValue("$id", entryId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }

        // SPOOL FAYLI QƏSDƏN SİLİNMİR: `MarkUploadedAsync`-dan fərqli olaraq bayt Drive-da
        // DEYİL — silinsə, şəkil birdəfəlik itərdi. Rədd səbəbi konfiqurasiya da ola bilər
        // (Root həddi 1 MB-a salıb); hədd geri qaldırıldıqda fayl yerindədir və admin
        // `RequeueRejectedAsync` ilə yenidən cəhd edə bilər.
        _log.LogError("EVIDENCE_UPLOAD_REJECTED entry_id={EntryId} reason={Reason}", entryId, Truncate(error, 200));
    }

    public async Task<DateTimeOffset> MarkLinkPendingAsync(
        string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var (attempts, nextAt) = await BumpAttemptAsync(
            entryId, nowUtc,
            // Status `UPLOADED` QALIR — fakt dəyişmir: fayl Drive-dadır. Yalnız bayraq qalxır,
            // yəni element `ClaimPendingAsync` seçiminə DÜŞMÜR və Drive-a ikinci nüsxə getmir.
            @"UPDATE evidence_uploads
                 SET link_pending = 1, attempts = $a, last_error = $e, next_attempt_at = $n
               WHERE id = $id AND status = 'UPLOADED'",
            error, ct).ConfigureAwait(false);

        _log.LogError(
            "EVIDENCE_LINK_RETRY_SCHEDULED entry_id={EntryId} attempts={Attempts} next_attempt_at={Next} " +
            "impact=şəkil-Drive-dadır-sahib-sətrindəki-istinad-hələ-yazılmayıb",
            entryId, attempts, nextAt);
        return nextAt;
    }

    public async Task MarkLinkWrittenAsync(string entryId, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            // `last_error` da təmizlənir: sətir artıq tam bitmiş vəziyyətdədir və köhnə xəta
            // mətnini saxlamaq diaqnostikada yanlış siqnal olardı.
            cmd.CommandText = "UPDATE evidence_uploads SET link_pending = 0, last_error = NULL WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", entryId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public async Task<IReadOnlyList<PendingUpload>> ClaimPendingLinksAsync(
        DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
    {
        var staleAt = nowUtc.AddSeconds(StaleAfterSeconds());
        List<PendingUpload> rows;

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, ct).ConfigureAwait(false);

            await using (var select = conn.CreateCommand())
            {
                select.Transaction = tx;
                select.CommandText = SelectAll + @"
                     WHERE status = 'UPLOADED' AND link_pending = 1
                       AND next_attempt_at <= $now AND tenant_id = $t
                     ORDER BY seq LIMIT $lim";
                select.Parameters.AddWithValue("$now", Iso(nowUtc));
                select.Parameters.AddWithValue("$t", _tenantId.ToString());
                select.Parameters.AddWithValue("$lim", limit);
                rows = new List<PendingUpload>(await ReadAllAsync(select, ct).ConfigureAwait(false));
            }

            // STATUS DƏYİŞMİR (claim-dən FƏRQ): `PROCESSING`-ə keçirsək, bağlantı yazısının
            // ortasında çökmüş proses növbəti dövrədə faylı Drive-a İKİNCİ dəfə yükləyərdi.
            // İkiqat işi `next_attempt_at` özü əngəlləyir — ən pis hal, bir `UPDATE`-in
            // təkrarıdır və o, idempotentdir (eyni dəyər yazılır).
            foreach (var row in rows)
            {
                await using var update = conn.CreateCommand();
                update.Transaction = tx;
                update.CommandText = "UPDATE evidence_uploads SET next_attempt_at = $stale WHERE id = $id";
                update.Parameters.AddWithValue("$stale", Iso(staleAt));
                update.Parameters.AddWithValue("$id", row.Id);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }

        return rows;
    }

    public async Task<bool> RequeueRejectedAsync(
        string entryId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        bool requeued;

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            string? spoolPath = null;
            string? status = null;
            await using (var read = conn.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT spool_path, status FROM evidence_uploads WHERE id = $id";
                read.Parameters.AddWithValue("$id", entryId);
                await using var r = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    spoolPath = r.GetString(0);
                    status = r.GetString(1);
                }
            }

            // Yalnız REJECTED-dən çıxış: UPLOADED sətri geri qaytarmaq eyni şəkli Drive-a
            // ikinci dəfə yükləyərdi; PENDING/PROCESSING üçün isə əməliyyatın mənası yoxdur.
            // Spool faylı əl ilə silinibsə də geri qaytarılmır — PENDING etmək daha pis
            // vəziyyət yaradardı: işçi oxu xətası alar və onu backoff ilə ƏBƏDİ təkrarlayardı.
            if (status != nameof(UploadStatus.Rejected).ToUpperInvariant()
                || spoolPath is null || !File.Exists(spoolPath))
            {
                requeued = false;
            }
            else
            {
                await using var update = conn.CreateCommand();
                update.Transaction = tx;
                // `attempts` sıfırlanmır: o, «neçə dəfə cəhd edilib» tarixidir və onu silmək
                // diaqnostikanı korlayardı.
                update.CommandText = @"
                    UPDATE evidence_uploads SET status = 'PENDING', last_error = NULL, next_attempt_at = $now
                     WHERE id = $id";
                update.Parameters.AddWithValue("$now", Iso(nowUtc));
                update.Parameters.AddWithValue("$id", entryId);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                requeued = true;
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }

        if (requeued)
            _log.LogWarning(
                "EVIDENCE_UPLOAD_REQUEUED entry_id={EntryId} impact=növbəti-dövrədə-yenidən-validasiyadan-keçəcək",
                entryId);
        else
            _log.LogWarning(
                "EVIDENCE_UPLOAD_REQUEUE_SKIPPED entry_id={EntryId} reason=sətir-REJECTED-deyil-və-ya-spool-faylı-yoxdur",
                entryId);
        return requeued;
    }

    /// <summary>
    /// Tam bitmiş işin qeydini silir. <b>Üç istisna:</b> (1) <c>REJECTED</c> — spool faylı
    /// diskdə qalır və requeue onu geri qaytara bilər, sətri silsək fayl sahibsiz qalar;
    /// (2) <c>link_pending = 1</c> — sahib sətrinə istinad hələ yazılmayıb, silmək cəriməni
    /// əbədi sübutsuz qoyardı; (3) <c>PENDING</c>/<c>PROCESSING</c> — iş hələ bitməyib.
    /// </summary>
    public async Task<int> PurgeUploadedAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
    {
        var deleted = new List<(string Id, string SpoolPath)>();

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (var select = conn.CreateCommand())
            {
                select.Transaction = tx;
                select.CommandText = @"
                    SELECT id, spool_path FROM evidence_uploads
                     WHERE status = 'UPLOADED' AND link_pending = 0
                       AND uploaded_at IS NOT NULL AND uploaded_at < $cutoff AND tenant_id = $t";
                select.Parameters.AddWithValue("$cutoff", Iso(olderThanUtc));
                select.Parameters.AddWithValue("$t", _tenantId.ToString());
                await using var r = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    deleted.Add((r.GetString(0), r.GetString(1)));
            }

            foreach (var (id, _) in deleted)
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM evidence_uploads WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }

        // Normal axında `MarkUploadedAsync` faylı artıq silib; `deleteSpool: false` ilə
        // yüklənmiş sətirlər üçün fayl qalır və sətir gedəndən sonra onu tapan olmazdı.
        foreach (var (_, spoolPath) in deleted) TryDeleteSpool(spoolPath);

        if (deleted.Count > 0)
            _log.LogInformation("EVIDENCE_QUEUE_PURGED deleted={Count} older_than={Cutoff}", deleted.Count, olderThanUtc);
        return deleted.Count;
    }

    // ------------------------------- daxili ---------------------------------- //

    private async Task<(int Attempts, DateTimeOffset NextAt)> BumpAttemptAsync(
        string entryId, DateTimeOffset nowUtc, string updateSql, string error, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            var attempts = 0;
            await using (var read = conn.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT attempts FROM evidence_uploads WHERE id = $id";
                read.Parameters.AddWithValue("$id", entryId);
                var value = await read.ExecuteScalarAsync(ct).ConfigureAwait(false);
                attempts = value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            attempts += 1;

            var schedule = _options.BackoffSeconds.Count > 0 ? _options.BackoffSeconds : new[] { 30, 120, 600 };
            var delay = schedule[Math.Min(attempts - 1, schedule.Count - 1)];
            var nextAt = nowUtc.AddSeconds(delay);

            await using (var update = conn.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = updateSql;
                update.Parameters.AddWithValue("$a", attempts);
                update.Parameters.AddWithValue("$e", Truncate(error));
                update.Parameters.AddWithValue("$n", Iso(nextAt));
                update.Parameters.AddWithValue("$id", entryId);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return (attempts, nextAt);
        }
        finally { _writeGate.Release(); }
    }

    private int StaleAfterSeconds() =>
        _options.ClaimStaleAfterSeconds > 0 ? _options.ClaimStaleAfterSeconds : 600;

    private static async Task<IReadOnlyList<PendingUpload>> ReadAllAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<PendingUpload>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new PendingUpload(
                Id: r.GetString(0),
                TenantId: Guid.Parse(r.GetString(1)),
                OwnerType: Enum.Parse<UploadOwnerType>(r.GetString(2)),
                OwnerId: r.GetString(3),
                StoreId: Guid.Parse(r.GetString(4)),
                FileName: r.GetString(5),
                SpoolPath: r.GetString(6),
                TakenAtUtc: ParseIso(r.GetString(7)),
                Attempts: (int)r.GetInt64(8),
                Status: ParseStatus(r.GetString(9)),
                LastError: r.IsDBNull(10) ? null : r.GetString(10),
                IsEncrypted: r.GetInt64(11) != 0,
                DriveFileId: r.IsDBNull(12) ? null : r.GetString(12),
                ConnectionId: r.IsDBNull(13) ? null : r.GetString(13),
                LinkPending: r.GetInt64(14) != 0));
        }
        return list;
    }

    /// <summary>Şifrələmə AAD-i — sətrin ÖZ ID-sinə bağlanır. Yazan (<c>EnqueueAsync</c>) və
    /// oxuyan (<c>ReadPlaintextAsync</c>) EYNİ funksiyanı çağırır; iki ayrı yerdə təkrarlanan
    /// sətir AAD uyğunsuzluğu riski yaradardı.</summary>
    private static string SpoolContext(string entryId) => $"evidence_upload:{entryId}";

    /// <summary>«O» formatı invariant mədəniyyətdə: <c>ar-SA</c> kimi lokalda (Hicri təqvim)
    /// mədəniyyət-asılı ayrıştırma <c>FormatException</c> atır və bütün növbə dayanır
    /// (<c>SqliteOfflineBuffer</c>-dəki eyni düzəliş).</summary>
    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseIso(string value) =>
        DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static UploadStatus ParseStatus(string raw) => raw switch
    {
        "PENDING" => UploadStatus.Pending,
        "PROCESSING" => UploadStatus.Processing,
        "UPLOADED" => UploadStatus.Uploaded,
        "FAILED" => UploadStatus.Failed,
        "REJECTED" => UploadStatus.Rejected,
        _ => throw new StorageException($"Naməlum upload status: {raw}"),
    };

    private static string Truncate(string value, int max = 500) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length > max ? value[..max] : value);

    private void TryDeleteSpool(string path)
    {
        try { File.Delete(path); }
        catch (IOException ex) { _log.LogWarning(ex, "EVIDENCE_SPOOL_DELETE_FAILED path={Path}", path); }
        catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "EVIDENCE_SPOOL_DELETE_FAILED path={Path}", path); }
    }
}
